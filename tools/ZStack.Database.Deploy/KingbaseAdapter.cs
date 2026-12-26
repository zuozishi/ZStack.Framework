using System.Data.Common;
using Kdbndp;
using SqlSugar;

namespace ZStack.Database.Deploy;

internal sealed class KingbaseAdapter : PostgresCompatibleAdapter
{
    private readonly KdbndpConnectionStringBuilder _settings;

    public KingbaseAdapter(string connection)
    {
        _settings = new KdbndpConnectionStringBuilder(connection) { Pooling = false, Enlist = false };
        Require(!string.IsNullOrWhiteSpace(_settings.Host) && !string.IsNullOrWhiteSpace(_settings.Database));
        if (string.IsNullOrWhiteSpace(_settings.SearchPath))
        {
            _settings.SearchPath = "public";
        }
        if (_settings.SearchPath is not ("public" or "dbo"))
        {
            throw new InputError("KingbaseES 仅支持 public 或 dbo 架构。");
        }
    }

    protected override string Schema => _settings.SearchPath;

    protected override void ValidateSession(DbConnection db)
    {
        // V9R1 的 SQL Server 模式没有 Kdbndp 绑定 Int64 所需的 sys.bigint。
        using var check = Command(db, null, """
            SELECT current_setting('database_mode'), current_schema(),
                   EXISTS (SELECT 1 FROM sys_catalog.sys_type t
                           JOIN sys_catalog.sys_namespace n ON n.oid = t.typnamespace
                           WHERE n.nspname = 'sys' AND t.typname = 'bigint')
            """);
        using var reader = check.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(1) || reader.GetString(1) != Schema)
        {
            throw new InputError("KingbaseES 需要可访问的目标架构。SQL Server 兼容库可指定 Search Path=dbo。");
        }

        var mode = reader.GetString(0);
        ValidateMode(mode);
        if (mode == "sqlserver" && !reader.GetBoolean(2))
        {
            throw new InputError("该金仓 SQL Server 兼容库缺少 Kdbndp 所需的 sys.bigint 类型，请使用 V9R4。");
        }
        if (Schema == "dbo" && mode != "sqlserver")
        {
            throw new InputError("dbo 仅用于金仓 SQL Server 兼容模式。");
        }
    }

    internal static void ValidateMode(string mode)
    {
        if (mode is not ("pg" or "oracle" or "sqlserver"))
        {
            throw new InputError("KingbaseES 仅支持 PG、Oracle 和 SQL Server 兼容模式。");
        }
    }

    internal static void ConfigureCodeFirst(SqlSugarClient client)
    {
        // SQL Server 模式将 [1] 解析为标识符，且其列视图没有 udt_name。
        // 只适配 SqlSugar 的列元数据查询，不处理自定义脚本和应用 SQL。
        client.Aop.OnExecutingChangeSql = (sql, parameters) =>
        {
            if (sql.Contains("sys_constraint.conkey[1]", StringComparison.Ordinal))
            {
                sql = sql.Replace("= sys_constraint.conkey[1]", "= ANY(sys_constraint.conkey)", StringComparison.Ordinal)
                    .Replace("pcolumn.udt_name", "pcolumn.data_type", StringComparison.Ordinal);
            }
            return new(sql, parameters);
        };

        client.CurrentConnectionConfig.ConfigureExternalServices.EntityService += (property, column) =>
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (type == typeof(DateTime) && string.IsNullOrEmpty(column.DataType))
            {
                column.DataType = Timestamp;
            }
        };
    }

    // SQL Server 模式下单独的 timestamp 是 rowversion。
    internal const string Timestamp = "timestamp without time zone";

    protected override void AcquireLock(DbConnection db, DbTransaction? tx, int timeout, CancellationToken token)
    {
        base.AcquireLock(db, tx, timeout, token);
        // SqlSugar 的金仓 CodeFirst 通过未限定架构的 sys_tables 等视图读取列和主键。
        // 保留指定架构作为建表目标，仅在本次迁移事务中追加系统目录。
        using var path = Command(db, tx, $"SET LOCAL search_path TO {Schema}, sys_catalog");
        path.ExecuteNonQuery();
    }

    public override DbType Type => DbType.Kdbndp;
    internal override DbConnection OpenConnection() => new KdbndpConnection(_settings.ConnectionString);
}
