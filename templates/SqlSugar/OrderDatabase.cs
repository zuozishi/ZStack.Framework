using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using ZStack.SqlSugar;
#if (EnableQueryCache)
using ZStack.SqlSugar.Caching;
#endif

public static class OrderDatabaseExtensions
{
    public static void AddOrderDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("Orders");
#if (!SqlSugarServer)
        connection ??= "Data Source=:memory:";
#endif
        if (string.IsNullOrWhiteSpace(connection))
        {
            throw new OrderDatabaseException("请通过机密配置提供 ConnectionStrings__Orders。");
        }

        // 在创建客户端之前校验驱动参数，避免释放无效客户端时再次抛出含连接信息的异常。
        DbType provider;
        try
        {
#if (!SqlSugarServer)
            _ = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connection);
            provider = DbType.Sqlite;
#elif (SqlSugarProvider == "postgresql")
            _ = new Npgsql.NpgsqlConnectionStringBuilder(connection);
            provider = DbType.PostgreSQL;
#elif (SqlSugarProvider == "mysql")
            _ = new MySqlConnector.MySqlConnectionStringBuilder(connection);
            provider = DbType.MySql;
#elif (SqlSugarProvider == "sqlserver")
            _ = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection);
            provider = DbType.SqlServer;
#elif (SqlSugarProvider == "oracle")
            _ = new Oracle.ManagedDataAccess.Client.OracleConnectionStringBuilder(connection);
            provider = DbType.Oracle;
#elif (SqlSugarProvider == "kingbase")
            _ = new Kdbndp.KdbndpConnectionStringBuilder(connection);
            provider = DbType.Kdbndp;
#endif
        }
        catch (Exception)
        {
            throw new OrderDatabaseException("ConnectionStrings__Orders 不是有效的数据库连接串。");
        }

        services.AddZStackSqlSugar(configuration.GetSection("DbConnection"));
        services.Configure<DbConnectionOptions>(options =>
        {
            options.ConnectionConfigs = [new DbConnectionConfig { DbType = provider, ConnectionString = connection }];
        });
#if (EnableQueryCache)
        services.AddZStackSqlSugarQueryCache("orders-v1");
#endif
        services.AddScoped<OrderDatabase>();
    }
}

public sealed record OrderDatabaseResult(string Provider, int Value);

public sealed class OrderDatabaseException(string message) : InvalidOperationException(message);

public sealed class OrderDatabase(ISqlSugarService databases)
{
    public async Task<OrderDatabaseResult> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var client = databases.Get();
#if (!EnableQueryCache)
#if (SqlSugarProvider == "oracle")
            const string sql = "SELECT 1 FROM DUAL";
#else
            const string sql = "SELECT 1";
#endif
#endif
#if (EnableQueryCache)
#if (SqlSugarProvider == "oracle")
            const string probe = "SELECT 1 AS ProbeValue FROM DUAL";
#else
            const string probe = "SELECT 1 AS ProbeValue";
#endif
            var rows = await client.SqlQueryable<OrderProbe>(probe).WithCache(60).ToListAsync(cancellationToken);
            var value = rows.Single().ProbeValue;
#else
            var value = await client.Ado.GetIntAsync(sql, null, cancellationToken);
#endif
            return new OrderDatabaseResult(client.CurrentConnectionConfig.DbType.ToString(), value);
        }
        catch (Exception)
        {
            // 驱动异常可能包含连接信息，避免将原始异常交给日志或响应。
            cancellationToken.ThrowIfCancellationRequested();
            throw new OrderDatabaseException("SqlSugar 查询失败，请检查 ConnectionStrings__Orders 和数据库访问权限。");
        }
    }
}

#if (EnableQueryCache)
public sealed class OrderProbe
{
    public int ProbeValue { get; set; }
}
#endif
