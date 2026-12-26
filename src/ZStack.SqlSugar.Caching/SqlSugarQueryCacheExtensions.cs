using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using ZStack.Caching;

namespace ZStack.SqlSugar.Caching;

/// <summary>为 SqlSugar 的 WithCache 查询选择宿主的通用缓存后端。</summary>
public static class SqlSugarQueryCacheExtensions
{
    /// <summary>将当前宿主的查询结果存入 IZStackCache。映射和反射仍使用数据源的本地缓存。</summary>
    /// <param name="services">宿主服务集合。应用需同时注册 ZStack.SqlSugar 和一种通用缓存后端。</param>
    /// <param name="scope">共享相同数据库与序列化契约的应用使用相同标识。数据源名自动参与隔离。</param>
    public static IServiceCollection AddZStackSqlSugarQueryCache(this IServiceCollection services, string scope)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        if (scope.Length > 128 || scope != scope.Trim() || scope.Any(char.IsControl))
        {
            throw new ArgumentException("查询缓存作用域最多 128 个字符，不能带首尾空白或控制字符。", nameof(scope));
        }

        if (services.Any(d => d.ServiceType == typeof(Registration)))
        {
            throw new InvalidOperationException("同一宿主只能注册一次 SqlSugar 查询缓存。");
        }

        services.AddSingleton(new Registration());
        services.AddOptions<DbConnectionOptions>().PostConfigure<IZStackCache>((options, cache) =>
        {
            var configure = options.ConfigureClient;
            options.ConfigureClient = client =>
            {
                var config = client.CurrentConnectionConfig;
                config.ConfigureExternalServices.DataInfoCacheService =
                    new QueryCache(cache, client.Ado, scope, (string)config.ConfigId);
                configure?.Invoke(client);
            };
        });
        return services;
    }

    /// <summary>提交后使当前作用域与数据源的所有查询结果失效。事务中或未启用适配器时抛出异常。</summary>
    public static Task InvalidateQueryCacheAsync(this ISqlSugarClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (client.CurrentConnectionConfig.ConfigureExternalServices.DataInfoCacheService is not QueryCache cache)
        {
            throw new InvalidOperationException("当前客户端未启用 ZStack SqlSugar 查询缓存。");
        }
        return cache.InvalidateAsync(cancellationToken);
    }

    private sealed class Registration;
}
