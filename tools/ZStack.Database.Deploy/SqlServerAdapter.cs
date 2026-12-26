using System.Data.Common;
using Microsoft.Data.SqlClient;
using SqlSugar;

namespace ZStack.Database.Deploy;

internal sealed class SqlServerAdapter : ServerAdapter
{
    private readonly SqlConnectionStringBuilder _settings;

    public SqlServerAdapter(string connection)
    {
        _settings = new SqlConnectionStringBuilder(connection) { Pooling = false, Enlist = false };
        Require(!string.IsNullOrWhiteSpace(_settings.DataSource) && !string.IsNullOrWhiteSpace(_settings.InitialCatalog));
        if (!string.IsNullOrEmpty(_settings.AttachDBFilename))
        {
            throw new InputError("SQL Server 不允许附加数据库文件。");
        }
    }

    public override DbType Type => DbType.SqlServer;
    public override bool Atomic => true;
    internal override DbConnection OpenConnection() => new SqlConnection(_settings.ConnectionString);

    protected override string HistoryName => "dbo.__zstack_migrations";
    protected override string ExistsSql => "SELECT CASE WHEN OBJECT_ID(N'dbo.__zstack_migrations', N'U') IS NULL THEN 0 ELSE 1 END";
    protected override string CreateSql => $"""
        CREATE TABLE {HistoryName} (
            migration_version bigint PRIMARY KEY, source_id nvarchar(256) NOT NULL,
            script_name nvarchar(2048) NOT NULL, digest varchar(64) NOT NULL, applied_utc varchar(40) NOT NULL
        )
        """;

    protected override void AcquireLock(DbConnection db, DbTransaction? tx, int timeout, CancellationToken token)
    {
        using var command = Command(db, tx, """
            SET XACT_ABORT ON;
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = N'ZStack.Database.Deploy',
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @wait;
            SELECT @result;
            """);
        command.CommandTimeout = timeout + 5;
        Bind(command, "wait", timeout * 1000);
        if (command.ExecuteScalar() is not int or < 0)
        {
            throw new LockError();
        }
    }
}
