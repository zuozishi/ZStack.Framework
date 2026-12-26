using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.Caching;

/// <summary>为当前宿主显式选择缓存后端。</summary>
public static class CacheExtensions
{
    /// <summary>仅当缓存使用本包的进程内后端时返回 true。共享后端需要另外协调跨实例写入。</summary>
    public static bool IsMemoryCache(this IZStackCache cache) => cache is JsonCache { IsMemory: true };

    /// <summary>启用独立的、有容量限制的进程内缓存。不会替换宿主的 IMemoryCache。</summary>
    public static IServiceCollection AddZStackMemoryCache(this IServiceCollection services,
        IConfigurationSection? section = null, Action<CacheOptions>? configure = null) =>
        Register(services, "memory", section, configure, _ => new MemoryStore());

    internal static IServiceCollection Register(IServiceCollection services, string backend,
        IConfigurationSection? section, Action<CacheOptions>? configure, Func<IServiceProvider, ICacheStore> store)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => !d.IsKeyedService && d.ServiceType == typeof(IZStackCache)))
        {
            throw new InvalidOperationException("同一宿主只能选择一个通用缓存后端。");
        }
        var settings = CacheOptions.Read(backend, section, configure);
        services.AddSingleton(settings);
        services.AddSingleton(store);
        return services.AddSingleton<IZStackCache>(sp => new JsonCache(settings, sp.GetRequiredService<ICacheStore>()));
    }
}

internal interface ICacheStore
{
    Task<CacheData?> ReadAsync(string key, CancellationToken token);
    Task<IReadOnlyList<string>> SearchAsync(CacheKeyPattern pattern, int limit, CancellationToken token);
    Task WriteAsync(string key, byte[] bytes, CacheExpiration expiration, CancellationToken token);
    Task RemoveAsync(string key, CancellationToken token);
}

internal sealed record CacheData(byte[] Bytes, TimeSpan TimeToLive);
