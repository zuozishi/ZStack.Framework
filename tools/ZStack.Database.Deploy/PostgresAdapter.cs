using System.Data.Common;
using System.Diagnostics;
using Npgsql;
using SqlSugar;

namespace ZStack.Database.Deploy;

internal sealed class PostgresAdapter : PostgresCompatibleAdapter
{
    private readonly NpgsqlConnectionStringBuilder _settings;

    public PostgresAdapter(string connection)
    {
        _settings = new NpgsqlConnectionStringBuilder(connection) { Pooling = false, Enlist = false };
        Require(!string.IsNullOrWhiteSpace(_settings.Host) && !string.IsNullOrWhiteSpace(_settings.Database));
        if (!string.IsNullOrWhiteSpace(_settings.SearchPath) && _settings.SearchPath != "public")
        {
            throw new InputError("PostgreSQL 当前只支持 public 架构。");
        }

        _settings.SearchPath = "public";
    }

    public override DbType Type => DbType.PostgreSQL;
    internal override DbConnection OpenConnection() => new NpgsqlConnection(_settings.ConnectionString);
}

internal abstract class PostgresCompatibleAdapter : ServerAdapter
{
    public override bool Atomic => true;
    protected virtual string Schema => "public";
    protected override string HistoryName => $"{Schema}.__zstack_migrations";
    protected override string ExistsSql => $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema='{Schema}' AND table_name='__zstack_migrations'";
    protected override string CreateSql => $"""
        CREATE TABLE {HistoryName} (
            migration_version bigint PRIMARY KEY, source_id text NOT NULL,
            script_name text NOT NULL, digest varchar(64) NOT NULL, applied_utc varchar(40) NOT NULL
        )
        """;

    protected override void AcquireLock(DbConnection db, DbTransaction? tx, int timeout, CancellationToken token)
    {
        using var command = Command(db, tx, "SELECT pg_try_advisory_xact_lock(1579449611, 1)");
        var elapsed = Stopwatch.StartNew();
        while (command.ExecuteScalar() is not true)
        {
            token.ThrowIfCancellationRequested();
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(timeout))
            {
                throw new LockError();
            }

            token.WaitHandle.WaitOne(100);
        }
    }
}
