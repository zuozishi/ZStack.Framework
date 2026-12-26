using Hangfire.Redis.StackExchange;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ZStack.Hangfire.Redis;

/// <summary>为当前宿主注册独立的 Redis 任务存储。</summary>
public static class RedisHangfireExtensions
{
    /// <summary>首次解析存储时连接 Redis。默认使用连接串的 defaultDatabase，原生选项可覆盖。</summary>
    public static IServiceCollection AddZStackHangfireRedis(this IServiceCollection services,
        string connectionString, IConfigurationSection? section = null, Action<RedisStorageOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ConfigurationOptions connection;
        try
        {
            connection = ConfigurationOptions.Parse(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            throw new ArgumentException("Hangfire Redis 连接串格式无效。", nameof(connectionString));
        }
        if (connection.EndPoints.Count == 0 || connection.DefaultDatabase < 0)
        {
            throw new ArgumentException("Hangfire Redis 需要有效的地址和非负数据库编号。", nameof(connectionString));
        }

        // 不接管应用给缓存、发号等组件注册的默认连接。专用连接由创建它的容器释放。
        var key = typeof(RedisHangfireExtensions);
        services.AddZStackHangfire(sp =>
        {
            var options = new RedisStorageOptions { Db = connection.DefaultDatabase ?? 0 };
            configure?.Invoke(options);
            if (options.Db < 0 || string.IsNullOrWhiteSpace(options.Prefix))
            {
                throw new InvalidOperationException("Hangfire Redis 需要非负的 Db 和非空的 Prefix。");
            }
            return new RedisStorage(sp.GetRequiredKeyedService<IConnectionMultiplexer>(key), options);
        }, section);
        return services.AddKeyedSingleton<IConnectionMultiplexer>(key, (_, _) =>
            ConnectionMultiplexer.Connect(connection.Clone()));
    }
}
