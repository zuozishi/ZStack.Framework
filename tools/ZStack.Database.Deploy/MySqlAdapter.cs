using System.Data.Common;
using System.Globalization;
using MySqlConnector;
using SqlSugar;

namespace ZStack.Database.Deploy;

internal sealed class MySqlAdapter : ServerAdapter
{
    private readonly MySqlConnectionStringBuilder _settings;

    public MySqlAdapter(string connection)
    {
        _settings = new MySqlConnectionStringBuilder(connection)
        {
            Pooling = false,
            AutoEnlist = false,
            AllowLoadLocalInfile = false
        };
        Require(!string.IsNullOrWhiteSpace(_settings.Server) && !string.IsNullOrWhiteSpace(_settings.Database));
    }

    public override DbType Type => DbType.MySql;
    public override bool Atomic => false;
    internal override DbConnection OpenConnection() => new MySqlConnection(_settings.ConnectionString);

    protected override string HistoryName => "__zstack_migrations";
    protected override string ExistsSql => "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema=DATABASE() AND table_name='__zstack_migrations'";
    protected override string CreateSql => $"""
        CREATE TABLE {HistoryName} (
            migration_version bigint PRIMARY KEY, source_id varchar(256) NOT NULL,
            script_name varchar(2048) NOT NULL, digest varchar(64) NOT NULL, applied_utc varchar(40) NULL
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
        """;

    protected override void AcquireLock(DbConnection db, DbTransaction? tx, int timeout, CancellationToken token)
    {
        using var command = Command(db, tx, "SELECT GET_LOCK(SHA2(CONCAT('zstack:', LOWER(DATABASE())), 256), @wait)");
        command.CommandTimeout = timeout + 5;
        Bind(command, "wait", timeout);
        if (Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) != "1")
        {
            throw new LockError();
        }
    }
}
