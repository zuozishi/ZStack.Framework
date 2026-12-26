using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using SqlSugar;

namespace ZStack.Database.Deploy;

// 服务端数据库必须已存在。只读计划不执行任何用户 SQL，避免序列、隐式提交等副作用。
internal abstract class ServerAdapter : IDatabaseAdapter
{
    public abstract DbType Type { get; }
    public abstract bool Atomic { get; }
    public bool CanRehearse => false;

    internal abstract DbConnection OpenConnection();
    protected abstract string HistoryName { get; }
    protected abstract string ExistsSql { get; }
    protected abstract string CreateSql { get; }
    protected abstract void AcquireLock(DbConnection db, DbTransaction? tx, int timeout, CancellationToken token);

    protected virtual void ValidateSession(DbConnection db) { }
    protected virtual string Parameter => "@";
    protected virtual string Prepare(string sql) => sql;

    public DeploymentReport Run(Deployment deployment, Request request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var apply = request.Command == "apply";
        using var db = OpenConnection();
        db.Open();
        ValidateSession(db);
        using var tx = apply && Atomic ? db.BeginTransaction() : null;
        try
        {
            if (apply)
            {
                AcquireLock(db, tx, request.Timeout, token);
            }

            var session = new ServerSession(this, db, tx);
            var report = Migrator.Execute(session, deployment, request, false, token);
            token.ThrowIfCancellationRequested();
            tx?.Commit();
            return report;
        }
        catch (DbException)
        {
            token.ThrowIfCancellationRequested();
            throw new ScriptError("服务端操作失败，请核对部署权限、迁移历史表和数据库状态。");
        }
        // 未提交的事务由 Dispose 回滚。禁用连接池，确保会话锁随物理连接关闭释放。
    }

    protected static DbCommand Command(DbConnection db, DbTransaction? tx, string sql)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        return command;
    }

    protected static DbParameter Bind(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
        return parameter;
    }

    protected static void Require(bool condition)
    {
        if (!condition)
        {
            throw new InputError("服务端连接必须明确指定服务器和目标库。Oracle 需指定用户和数据源。");
        }
    }

    // 限制常见的脚本误操作。复杂 SQL、动态执行和对象权限仍需部署方审核。
    private static readonly Regex Reserved = new(
        @"__zstack_migrations|\b(COMMIT|ROLLBACK|SAVEPOINT|START\s+TRANSACTION|BEGIN\s+(TRAN|TRANSACTION|WORK)|USE|RELEASE_LOCK|DBMS_LOCK)\b|^\s*(GO|DELIMITER)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.NonBacktracking);

    public void Validate(Migration step)
    {
        if (step.Models.Length > 0)
        {
            return;
        }

        foreach (var sql in step.Statements())
        {
            if (Reserved.IsMatch(sql) || (this is PostgresCompatibleAdapter && PostgresControl.IsMatch(sql)))
            {
                throw new InputError($"版本 {step.Version} 包含保留的事务、切库、客户端批处理或部署管理指令。");
            }
        }
    }

    private static readonly Regex PostgresControl = new(
        @"(?:^|;)\s*(?:END|ABORT|BEGIN)\b|\bSET\s+(?:LOCAL\s+|SESSION\s+)?(?:SCHEMA|SEARCH_PATH)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.NonBacktracking);

    private sealed class ServerSession(ServerAdapter adapter, DbConnection db, DbTransaction? tx) : IDeploymentSession
    {
        private string Table => adapter.HistoryName;
        private string P => adapter.Parameter;

        public List<string> Check(Deployment deployment)
        {
            using var exists = Command(db, tx, adapter.ExistsSql);
            if (Convert.ToInt32(exists.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
            {
                return [];
            }

            using var read = Command(db, tx, $"""
                SELECT migration_version, source_id, script_name, digest, applied_utc
                FROM {Table} ORDER BY migration_version
                """);
            try
            {
                using var reader = read.ExecuteReader();
                return Migrator.CheckPrefix(reader, deployment);
            }
            catch (Exception ex) when (ex is DbException or InvalidCastException)
            {
                throw new HistoryError("无法读取迁移历史。请检查历史表结构和读取权限。");
            }
        }

        public void CreateHistory()
        {
            using var create = Command(db, tx, adapter.CreateSql);
            create.ExecuteNonQuery();
        }

        public (long? Changed, string AppliedUtc) Apply(string source, Migration step, CancellationToken token)
        {
            void BeforeWrite()
            {
                token.ThrowIfCancellationRequested();
                if (adapter.Atomic)
                {
                    return;
                }

                // 先通过建表前置检查，再单独提交未完成标记。中断后禁止自动重跑部分执行的版本。
                using var marker = db.BeginTransaction();
                Insert(marker, source, step, null);
                marker.Commit();
            }

            try
            {
                long? rows = null;
                if (step.Models.Length > 0)
                {
                    rows = CodeFirstRunner.Execute(db, tx, step, token, BeforeWrite);
                }
                else
                {
                    BeforeWrite();
                    foreach (var sql in step.Statements())
                    {
                        token.ThrowIfCancellationRequested();
                        using var command = Command(db, tx, adapter.Prepare(sql));
                        using var cancellation = token.Register(() => Cancel(command));
                        var count = command.ExecuteNonQuery();
                        if (count >= 0)
                        {
                            rows = (rows ?? 0) + count;
                        }
                    }
                }

                token.ThrowIfCancellationRequested();
                var stamp = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                if (adapter.Atomic)
                {
                    Insert(tx!, source, step, stamp);
                }
                else
                {
                    using var finish = Command(db, null, $"""
                        UPDATE {Table} SET applied_utc = {P}stamp
                        WHERE migration_version = {P}v AND digest = {P}sha AND applied_utc IS NULL
                        """);
                    Bind(finish, "stamp", stamp);
                    Bind(finish, "v", step.Version);
                    Bind(finish, "sha", step.Checksum);
                    CheckWritten(finish);
                }

                return (rows, stamp);
            }
            catch (DbException)
            {
                token.ThrowIfCancellationRequested();
                throw new ScriptError($"版本 {step.Version} 数据库操作失败，请核对脚本、表结构与部署权限。");
            }
        }

        private void Insert(DbTransaction transaction, string source, Migration step, string? stamp)
        {
            var timestamp = stamp is null ? "NULL" : P + "stamp";
            using var command = Command(db, transaction, $"""
                INSERT INTO {Table} (migration_version, source_id, script_name, digest, applied_utc)
                VALUES ({P}v, {P}src, {P}file_name, {P}sha, {timestamp})
                """);
            Bind(command, "v", step.Version);
            Bind(command, "src", source);
            Bind(command, "file_name", step.Script);
            Bind(command, "sha", step.Checksum);
            if (stamp is not null)
            {
                Bind(command, "stamp", stamp);
            }

            CheckWritten(command);
        }

        private static void CheckWritten(DbCommand command)
        {
            if (command.ExecuteNonQuery() != 1)
            {
                throw new HistoryError("写入迁移记录失败。请先核对数据库实际状态。");
            }
        }

        private static void Cancel(DbCommand command)
        {
            try
            {
                command.Cancel();
            }
            catch (DbException)
            {
                // 不把驱动异常带到 Ctrl+C 处理线程，提交前会再次检查取消。
            }
        }
    }
}
