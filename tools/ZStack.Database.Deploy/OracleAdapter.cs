using System.Data.Common;
using Oracle.ManagedDataAccess.Client;
using SqlSugar;

namespace ZStack.Database.Deploy;

internal sealed class OracleAdapter : ServerAdapter
{
    private readonly OracleConnectionStringBuilder _settings;

    public OracleAdapter(string connection)
    {
        _settings = new OracleConnectionStringBuilder(connection) { Pooling = false, Enlist = "false" };
        Require(!string.IsNullOrWhiteSpace(_settings.DataSource) && !string.IsNullOrWhiteSpace(_settings.UserID));
    }

    public override DbType Type => DbType.Oracle;
    public override bool Atomic => false;
    internal override DbConnection OpenConnection() => new OracleConnection(_settings.ConnectionString);

    protected override string Parameter => ":";
    protected override string HistoryName => "\"__zstack_migrations\"";
    protected override string ExistsSql => "SELECT COUNT(*) FROM user_tables WHERE table_name='__zstack_migrations'";
    protected override string CreateSql => $"""
        CREATE TABLE {HistoryName} (
            migration_version NUMBER(19) PRIMARY KEY, source_id NVARCHAR2(256) NOT NULL,
            script_name NVARCHAR2(1024) NOT NULL, digest VARCHAR2(64) NOT NULL, applied_utc VARCHAR2(40)
        )
        """;

    // SqlSugar 的 Oracle 元数据会把 NUMBER、VARCHAR2 等折叠为 Decimal、String。
    // 在持锁连接上读取原生类型和字符长度，避免把整数误判为小数或放宽全部类型检查。
    internal static List<DbColumnInfo> ReadColumns(DbConnection db, DbTransaction? tx, string table)
    {
        using var command = Command(db, tx, """
            SELECT c.column_name, c.data_type, c.char_length, c.nullable,
                   CASE WHEN EXISTS (
                       SELECT 1 FROM user_constraints k
                       JOIN user_cons_columns p ON p.constraint_name = k.constraint_name
                       WHERE k.table_name = c.table_name AND k.constraint_type = 'P'
                         AND k.status = 'ENABLED' AND p.column_name = c.column_name
                   ) THEN 1 ELSE 0 END
            FROM user_tab_columns c WHERE c.table_name = :table_name
            """);
        Bind(command, "table_name", table.ToUpperInvariant());
        using var reader = command.ExecuteReader();
        var columns = new List<DbColumnInfo>();
        while (reader.Read())
        {
            columns.Add(new DbColumnInfo
            {
                DbColumnName = reader.GetString(0),
                DataType = reader.GetString(1),
                Length = reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                IsNullable = reader.GetString(3) == "Y",
                IsPrimarykey = reader.GetInt32(4) == 1
            });
        }
        return columns;
    }

    protected override string Prepare(string sql)
    {
        var text = sql.Trim();
        return text.StartsWith("BEGIN", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("DECLARE", StringComparison.OrdinalIgnoreCase)
            ? text : text.TrimEnd(';');
    }

    protected override void AcquireLock(DbConnection db, DbTransaction? tx, int timeout, CancellationToken token)
    {
        using var command = (OracleCommand)Command(db, tx, """
            BEGIN
                :result := DBMS_LOCK.REQUEST(
                    DBMS_UTILITY.GET_HASH_VALUE('ZSTACK:' || SYS_CONTEXT('USERENV','CURRENT_SCHEMA'), 0, 1073741824),
                    DBMS_LOCK.X_MODE, :wait_time, FALSE);
            END;
            """);
        command.BindByName = true;
        command.CommandTimeout = timeout + 5;
        var result = command.Parameters.Add("result", OracleDbType.Int32, System.Data.ParameterDirection.Output);
        Bind(command, "wait_time", timeout);
        command.ExecuteNonQuery();
        if (result.Value?.ToString() != "0")
        {
            throw new LockError();
        }
    }
}
