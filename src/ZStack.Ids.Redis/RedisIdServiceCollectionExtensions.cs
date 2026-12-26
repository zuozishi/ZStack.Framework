using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace ZStack.Ids.Redis;

/// <summary>注册宿主管理的 Redis 雪花发号器。</summary>
public static class RedisIdServiceCollectionExtensions
{
    /// <summary>复用应用注册的 IConnectionMultiplexer。宿主启动前和停止后均禁止发号。</summary>
    public static IServiceCollection AddZStackRedisIds(this IServiceCollection services,
        Action<RedisWorkerOptions> configure, SnowflakeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        if (services.Any(d => !d.IsKeyedService && d.ServiceType == typeof(IIdGenerator)))
        {
            throw new InvalidOperationException("当前容器已注册 IIdGenerator。");
        }

        var worker = new RedisWorkerOptions();
        configure(worker);
        var policy = worker.Freeze(options);
        services.AddSingleton(sp => new RedisIdGenerator(
            sp.GetRequiredService<IConnectionMultiplexer>(), policy, sp.GetService<ILogger<RedisIdGenerator>>()));
        services.AddSingleton<IIdGenerator>(sp => sp.GetRequiredService<RedisIdGenerator>());
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<RedisIdGenerator>());
        return services;
    }
}
