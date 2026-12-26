using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace ZStack.Database.Deploy;

internal static class Migrator
{
    public static DeploymentReport Run(Deployment deployment, Request request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.Command == "apply")
        {
            return Apply(deployment, request, token);
        }

        // 只读打开现有文件。预览在完整的内存快照中执行，连历史表也不会写到目标库。
        var missing = !File.Exists(deployment.Database);
        if (request.Command == "status" && !missing)
        {
            using var source = Open(deployment.Database, SqliteOpenMode.ReadOnly, request.Timeout);
            return Execute(source, deployment, request, false, token);
        }

        using var preview = Open(":memory:", SqliteOpenMode.Memory, request.Timeout);
        if (!missing)
        {
            using var source = Open(deployment.Database, SqliteOpenMode.ReadOnly, request.Timeout);
            source.BackupDatabase(preview);
        }

        return Execute(preview, deployment, request, missing, token);
    }

    private static DeploymentReport Apply(Deployment deployment, Request request, CancellationToken token)
    {
        var file = deployment.Database;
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
                File.Move(temp, file, overwrite: false);
                return report;
            }
            finally
            {
                File.Delete(temp);
            }
        }
        finally
        {
            mutex.ReleaseMutex();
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
        var status = request.Command == "status";
        var apply = request.Command == "apply";
        // 写事务在读取历史前获取 SQLite 写锁。其他进程提交后，等待方重新计算待执行版本。
        using var tx = db.BeginTransaction(deferred: status);
        token.ThrowIfCancellationRequested();
        var history = MigrationHistory.Check(tx, deployment);
        var before = history.Count == 0 ? 0 : deployment.Migrations[history.Count - 1].Version;
        var target = request.Target ?? deployment.Migrations[^1].Version;
        if (target < before)
        {
            throw new HistoryError("目标版本低于已部署版本。请使用新的前向迁移修正。");
        }

        if (!status && history.Count == 0)
        {
            MigrationHistory.Create(tx);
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
            else if (!status)
            {
                changed = ScriptRunner.Run(tx, migration, token);
                var timestamp = MigrationHistory.Append(tx, deployment.Source, migration);
                state = apply ? "executed" : "planned";
                appliedUtc = apply ? timestamp : null;
            }

            steps.Add(new Step(migration.Version, migration.Script, migration.Shards, migration.Checksum,
                state, appliedUtc, changed));
        }

        token.ThrowIfCancellationRequested();
        tx.Commit();
        return new DeploymentReport(request.Command, deployment.Source, apply && missing,
            !apply && missing, before, apply ? target : before, target, steps);
    }
}
