using System.Text;
using Hangfire.PostgreSql;
using Hangfire.PostgreSql.Factories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ZStack.Hangfire.PostgreSql;

/// <summary>为当前宿主注册 PostgreSQL 任务存储。</summary>
public static class PostgreSqlHangfireExtensions
{
    /// <summary>连接串需包含 Host 和 Database。默认使用已有任务表，初始化节点可显式开启建表。</summary>
    public static IServiceCollection AddZStackHangfirePostgreSql(this IServiceCollection services,
        string connectionString, IConfigurationSection? section = null, Action<PostgreSqlStorageOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        NpgsqlConnectionStringBuilder connection;
        try
        {
            connection = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            throw new ArgumentException("Hangfire PostgreSQL 连接串格式无效。", nameof(connectionString));
        }
        if (string.IsNullOrWhiteSpace(connection.Host) || string.IsNullOrWhiteSpace(connection.Database))
        {
            throw new ArgumentException("请在 Hangfire PostgreSQL 连接串中指定 Host 和 Database。", nameof(connectionString));
        }

        return services.AddZStackHangfire(_ =>
        {
            var options = new PostgreSqlStorageOptions { PrepareSchemaIfNecessary = false };
            configure?.Invoke(options);
            // 安装脚本使用单个 Schema 标识符，避免拼入 SQL 或被 PostgreSQL 静默截断。
            var schema = options.SchemaName;
            if (string.IsNullOrEmpty(schema) || Encoding.UTF8.GetByteCount(schema) > 63 ||
                schema.Any(c => !char.IsLetterOrDigit(c) && c is not '_' and not '-'))
            {
                throw new InvalidOperationException("Hangfire PostgreSQL SchemaName 仅允许字母、数字、下划线和连字符，长度为 1 到 63 个 UTF-8 字节。");
            }
            return new PostgreSqlStorage(new NpgsqlConnectionFactory(connectionString, options), options);
        }, section);
    }
}
