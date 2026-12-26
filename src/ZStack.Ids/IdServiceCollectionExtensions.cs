using Microsoft.Extensions.DependencyInjection;

namespace ZStack.Ids;

/// <summary>将固定 WorkerId 发号器注册到独立服务容器。</summary>
public static class IdServiceCollectionExtensions
{
    /// <summary>在容器内共享一个发号器。禁止重复注册或与其他发号器混用。</summary>
    public static IServiceCollection AddZStackIds(this IServiceCollection services, int workerId, SnowflakeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => !d.IsKeyedService && d.ServiceType == typeof(IIdGenerator)))
        {
            throw new InvalidOperationException("当前容器已注册 IIdGenerator。");
        }

        options ??= new SnowflakeOptions();
        options.ValidateWorker(workerId);

        return services.AddSingleton<IIdGenerator>(sp =>
            new SnowflakeIdGenerator(workerId, options, sp.GetService<TimeProvider>()));
    }
}
