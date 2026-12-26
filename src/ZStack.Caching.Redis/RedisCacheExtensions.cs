using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ZStack.Caching.Redis;

/// <summary>为当前宿主选择 Redis 缓存。配置必须包含独立的 Prefix。</summary>
public static class RedisCacheExtensions
{
    /// <summary>首次使用时创建宿主独享的连接。使用连接串中的 defaultDatabase，由容器释放。</summary>
    public static IServiceCollection AddZStackRedisCache(this IServiceCollection services, string connectionString,
        IConfigurationSection? section = null, Action<CacheOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ConfigurationOptions options;
        try
        {
            options = ConfigurationOptions.Parse(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            throw new ArgumentException("Redis 缓存连接串格式无效。", nameof(connectionString));
        }
        if (options.EndPoints.Count == 0 || options.DefaultDatabase < 0)
        {
            throw new ArgumentException("Redis 缓存需要有效的地址和非负数据库编号。", nameof(connectionString));
        }
        options.IncludeDetailInExceptions = false;
        var key = typeof(RedisCacheExtensions);
        Register(services, section, configure,
            sp => sp.GetRequiredKeyedService<IConnectionMultiplexer>(key).GetDatabase());
        return services.AddKeyedSingleton<IConnectionMultiplexer>(key, (_, _) =>
            ConnectionMultiplexer.Connect(options.Clone()));
    }

    /// <summary>复用宿主已注册的 IConnectionMultiplexer 及其默认数据库。连接生命周期由宿主管理。</summary>
    public static IServiceCollection AddZStackRedisCache(this IServiceCollection services,
        IConfigurationSection? section = null, Action<CacheOptions>? configure = null) =>
        Register(services, section, configure, sp => sp.GetRequiredService<IConnectionMultiplexer>().GetDatabase());

    private static IServiceCollection Register(IServiceCollection services, IConfigurationSection? section,
        Action<CacheOptions>? configure, Func<IServiceProvider, IDatabase> database)
    {
        CacheExtensions.Register(services, "redis", section, configure,
            sp => new RedisStore(() => database(sp)));
        // 普通前缀不允许 ~，避免通配符搜索或删除普通缓存时碰到租约与受保护的值。
        return services.AddSingleton(sp =>
            new RedisLeaseCache(() => database(sp), "~" + sp.GetRequiredService<CacheSettings>().Prefix));
    }
}
