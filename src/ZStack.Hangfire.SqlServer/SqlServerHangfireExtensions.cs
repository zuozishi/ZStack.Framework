using Hangfire.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.Hangfire.SqlServer;

/// <summary>使用独立的 SQL Server 存储注册当前宿主的 Hangfire 客户端。</summary>
public static class SqlServerHangfireExtensions
{
    /// <summary>指定任务库和可选的 Hangfire 配置节。默认使用现有任务表，执行服务器需单独启用。</summary>
    /// <param name="services">当前宿主的服务集合。</param>
    /// <param name="connectionString">明确指定服务器和数据库的 Microsoft.Data.SqlClient 连接串。</param>
    /// <param name="section">重试、执行服务器和进度条配置。</param>
    /// <param name="configure">创建存储时配置原生选项，例如 SchemaName 和 PrepareSchemaIfNecessary。</param>
    public static IServiceCollection AddZStackHangfireSqlServer(this IServiceCollection services,
        string connectionString, IConfigurationSection? section = null, Action<SqlServerStorageOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ValidateConnection(connectionString);

        return services.AddZStackHangfire(_ =>
        {
            var options = new SqlServerStorageOptions
            {
                SqlClientFactory = SqlClientFactory.Instance,
                PrepareSchemaIfNecessary = false
            };
            configure?.Invoke(options);

            // 原生安装脚本会替换 Schema 占位符。只接受单个标识符，避免把 SQL 片段写入脚本。
            if (options.SchemaName is not { Length: > 0 and <= 128 } schema ||
                schema.Any(c => !char.IsLetterOrDigit(c) && c is not '_' and not '-'))
            {
                throw new InvalidOperationException("Hangfire SQL Server SchemaName 需要 1 到 128 个字母、数字、下划线或连字符。");
            }

            return new SqlServerStorage(connectionString, options);
        }, section);
    }

    private static void ValidateConnection(string connectionString)
    {
        SqlConnectionStringBuilder connection;
        try
        {
            connection = new SqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            // 驱动的解析异常可能回显连接串片段。
            throw new ArgumentException("Hangfire SQL Server 连接串格式无效。", nameof(connectionString));
        }
        if (string.IsNullOrWhiteSpace(connection.DataSource) || string.IsNullOrWhiteSpace(connection.InitialCatalog))
        {
            throw new ArgumentException("请在 Hangfire SQL Server 连接串中指定 Server 和 Database。", nameof(connectionString));
        }
    }
}
