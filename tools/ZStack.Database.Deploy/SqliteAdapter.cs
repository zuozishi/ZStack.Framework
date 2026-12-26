using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using SqlSugar;

namespace ZStack.Database.Deploy;

internal sealed class SqliteAdapter(string path) : IDatabaseAdapter
{
    public DbType Type => DbType.Sqlite;
    public bool Atomic => true;
    public bool CanRehearse => true;

    public static SqliteAdapter Create(string connectionString, string directory, Request request)
    {
        // 与运行库保持一致，避免同一连接串通过多个文件名别名指向不同目标。
        var options = new DbConnectionStringBuilder { ConnectionString = connectionString };
        if (new[] { "Data Source", "DataSource", "Filename" }.Count(options.ContainsKey) != 1 ||
            (options.TryGetValue("Mode", out var mode) &&
             mode.ToString()?.ToUpperInvariant() is not ("READWRITE" or "READONLY")))
        {
            throw new InputError("请指定唯一的 SQLite 文件，Mode 仅支持 ReadWrite 或 ReadOnly。");
        }

        var connection = new SqliteConnectionStringBuilder(connectionString);
        var file = connection.DataSource;
        if (string.IsNullOrWhiteSpace(file) || file == ":memory:" ||
            file.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(connection.Password) ||
            !string.IsNullOrEmpty(connection.Vfs))
        {
            throw new InputError("请指定普通 SQLite 文件路径。内存库、URI、密码及自定义 VFS 不受支持。");
        }

        if (connection.Mode == SqliteOpenMode.ReadOnly && request.Command == "apply")
        {
            throw new InputError("该数据源为只读，不能部署。");
        }

        return new SqliteAdapter(Path.GetFullPath(file, directory));
    }

    public DeploymentReport Run(Deployment deployment, Request request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.Command == "apply")
        {
            return Apply(deployment, request, token);
        }

        // 只读打开现有文件。预览在完整的内存快照中执行，连历史表也不会写到目标库。
        var missing = !File.Exists(path);
        if (request.Command == "status" && !missing)
        {
            using var source = Open(path, SqliteOpenMode.ReadOnly, request.Timeout);
            return Execute(source, deployment, request, false, token);
        }

        using var preview = Open(":memory:", SqliteOpenMode.Memory, request.Timeout);
        if (!missing)
        {
            using var source = Open(path, SqliteOpenMode.ReadOnly, request.Timeout);
            source.BackupDatabase(preview);
        }

        return Execute(preview, deployment, request, missing, token);
    }

    private DeploymentReport Apply(Deployment deployment, Request request, CancellationToken token)
    {
        var file = path;
        if (File.Exists(file))
        {
            return Update(file, deployment, request, token);
        }

        if (!request.Create)
        {
            throw new InputError("目标数据库不存在。请先 plan，确认后再使用 apply --create。");
        }

        // 新库尚无 SQLite 写锁可用。先按绝对路径互斥，再用同目录临时文件原子发布。
        var key = OperatingSystem.IsWindows() ? file.ToUpperInvariant() : file;
        var name = "ZStack.Deploy." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        using var mutex = new Mutex(false, name);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(request.Timeout)))
            {
                throw new LockError();
            }
        }
        catch (AbandonedMutexException)
        {
            // 前一个进程退出，当前线程已经获得互斥量。重新检查目标文件。
        }

        try
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(file))
            {
                return Update(file, deployment, request, token);
            }

            var temp = Path.Combine(Path.GetDirectoryName(file)!, $".zstack-{Guid.NewGuid():N}.tmp");
            File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None).Dispose();
            try
            {
                DeploymentReport report;
                using (var db = Open(temp, SqliteOpenMode.ReadWrite, request.Timeout))
                {
                    report = Execute(db, deployment, request, true, token);
                }

                token.ThrowIfCancellationRequested();
                RetrySharingViolation(() => File.Move(temp, file, overwrite: false), token);
                return report;
            }
            finally
            {
                RetrySharingViolation(() => File.Delete(temp), CancellationToken.None);
            }
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    // 外部读取者可能在关闭 SQLite 后短暂占用文件。只重试文件操作，不重放迁移。
    internal static void RetrySharingViolation(Action operation, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                operation();
                return;
            }
            catch (IOException error) when (OperatingSystem.IsWindows() && attempt < 6 &&
                (error.HResult & 0xffff) is 32 or 33)
            {
                Thread.Sleep(15 << attempt);
            }
        }
    }

    private static DeploymentReport Update(string path, Deployment deployment, Request request, CancellationToken token)
    {
        using var db = Open(path, SqliteOpenMode.ReadWrite, request.Timeout);
        return Execute(db, deployment, request, false, token);
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode, int timeout)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
            Cache = SqliteCacheMode.Private,
            ForeignKeys = true,
            DefaultTimeout = timeout
        }.ToString());
        try
        {
            db.Open();
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private static DeploymentReport Execute(SqliteConnection db, Deployment deployment, Request request,
        bool missing, CancellationToken token)
    {
        // 写事务在读取历史前获取 SQLite 写锁，在等待方获得锁后重新核对版本。
        using var tx = db.BeginTransaction(deferred: request.Command == "status");
        var report = Migrator.Execute(new Session(tx), deployment, request, missing, token);
        tx.Commit();
        return report;
    }

    private sealed class Session(SqliteTransaction tx) : IDeploymentSession
    {
        public List<string> Check(Deployment deployment) => MigrationHistory.Check(tx, deployment);

        public void CreateHistory() => MigrationHistory.Create(tx);

        public (long? Changed, string AppliedUtc) Apply(string source, Migration step, CancellationToken token)
        {
            long? changed = null;
            if (step.Models.Length == 0)
            {
                changed = ScriptRunner.Run(tx, step, token);
            }
            else
            {
                changed = CodeFirstRunner.Execute(tx.Connection!, tx, step, token);
            }

            token.ThrowIfCancellationRequested();
            return (changed, MigrationHistory.Append(tx, source, step));
        }
    }
}
