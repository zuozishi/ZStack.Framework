using System.Data.Common;
using System.Globalization;
using SqlSugar;

namespace ZStack.Database.Deploy;

internal interface IDatabaseAdapter
{
    DbType Type { get; }
    bool Atomic { get; }
    bool CanRehearse { get; }
    void Validate(Migration step) { }
    DeploymentReport Run(Deployment deployment, Request request, CancellationToken token);
}

internal static class DatabaseAdapters
{
    public static IDatabaseAdapter Select(string? type, string connection, string directory, Request request)
    {
        try
        {
            IDatabaseAdapter adapter = type?.ToUpperInvariant() switch
            {
                "SQLITE" => SqliteAdapter.Create(connection, directory, request),
                "KDBNDP" => new KingbaseAdapter(connection),
                "POSTGRESQL" => new PostgresAdapter(connection),
                "SQLSERVER" => new SqlServerAdapter(connection),
                "MYSQL" => new MySqlAdapter(connection),
                "ORACLE" => new OracleAdapter(connection),
                _ => throw new InputError("DbType 仅支持 Sqlite、PostgreSQL、Kdbndp、SqlServer、MySql 或 Oracle。")
            };
            if (request.Create && adapter.Type != DbType.Sqlite)
            {
                throw new InputError("--create 仅用于 SQLite。请先准备好服务端数据库和部署所需的权限。");
            }
            if (adapter.Atomic && request.AllowNonAtomic)
            {
                throw new InputError("--allow-non-transactional 仅适用于 MySQL 和 Oracle。");
            }
            if (!adapter.Atomic && request.Command == "apply" && !request.AllowNonAtomic)
            {
                throw new InputError("MySQL 和 Oracle 部署可能部分提交。请确认备份后显式指定 --allow-non-transactional。");
            }

            return adapter;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidOperationException or NotSupportedException)
        {
            throw new InputError("所选数据源的 ConnectionString 无效。");
        }
    }
}

internal interface IDeploymentSession
{
    List<string> Check(Deployment deployment);
    void CreateHistory();
    (long? Changed, string AppliedUtc) Apply(string source, Migration step, CancellationToken token);
}

// 适配器负责打开数据库、获取锁及提交。历史前缀、目标版本和每个步骤的状态只在这里判断。
internal static class Migrator
{
    public static DeploymentReport Execute(IDeploymentSession session, Deployment deployment, Request request,
        bool missing, CancellationToken token)
    {
        var adapter = deployment.Adapter;
        var rehearse = request.Command == "plan" && adapter.CanRehearse;
        var apply = request.Command == "apply";
        token.ThrowIfCancellationRequested();
        var history = session.Check(deployment);
        var before = history.Count == 0 ? 0 : deployment.Migrations[history.Count - 1].Version;
        var target = request.Target ?? deployment.Migrations[^1].Version;
        if (target < before)
        {
            throw new HistoryError("目标版本低于已部署版本。请使用新的前向迁移修正。");
        }

        if ((apply || rehearse) && history.Count == 0)
        {
            session.CreateHistory();
        }

        var steps = new List<Step>();
        foreach (var migration in deployment.Migrations)
        {
            token.ThrowIfCancellationRequested();
            var state = "pending";
            string? appliedUtc = null;
            long? changed = null;
            if (migration.Version <= before)
            {
                state = "applied";
                appliedUtc = history[steps.Count];
            }
            else if (migration.Version > target)
            {
                state = "deferred";
            }
            else if (request.Command == "plan" && !rehearse)
            {
                state = "listed";
            }
            else if (apply || rehearse)
            {
                var result = session.Apply(deployment.Source, migration, token);
                changed = result.Changed;
                var timestamp = result.AppliedUtc;
                state = apply ? "executed" : "planned";
                appliedUtc = apply ? timestamp : null;
            }

            steps.Add(new Step(migration.Version, migration.Script, migration.Shards, migration.Checksum,
                state, appliedUtc, changed, migration.Models.Select(m => m.Table).ToArray(),
                migration.Script == "AddColumns"
                    ? migration.Models.SelectMany(m => m.Added.Select(c => $"{m.Table}.{c.DbColumnName}")).ToArray()
                    : [],
                migration.Seed is null ? null : migration.Seed.Updates.Length == 0 ? "InsertOnly" : "Upsert"));
        }

        token.ThrowIfCancellationRequested();
        return new DeploymentReport(request.Command, deployment.Source, apply && missing,
            !apply && missing, before, apply ? target : before, target, steps, adapter.Type.ToString(),
            adapter.CanRehearse ? "snapshot" : "metadata", adapter.Atomic ? "batch" : "nonAtomic");
    }

    public static List<string> CheckPrefix(DbDataReader reader, Deployment deployment)
    {
        var history = new List<string>();
        while (reader.Read())
        {
            if (history.Count >= deployment.Migrations.Count)
            {
                throw new HistoryError("清单中缺少已部署版本，请恢复完整历史。");
            }

            var migration = deployment.Migrations[history.Count];
            if (reader.IsDBNull(4))
            {
                throw new HistoryError($"版本 {migration.Version} 存在未完成的部署。请核对实际结构和数据，恢复一致状态后再部署。");
            }
            if (reader.GetInt64(0) != migration.Version || reader.GetString(1) != deployment.Source ||
                reader.GetString(2) != migration.Script || reader.GetString(3) != migration.Checksum ||
                !DateTimeOffset.TryParseExact(reader.GetString(4), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _))
            {
                throw new HistoryError($"版本 {migration.Version} 与目标库历史不匹配。请核对数据源并恢复原清单和脚本。");
            }

            history.Add(reader.GetString(4));
        }

        return history;
    }
}
