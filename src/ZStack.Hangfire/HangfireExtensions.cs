using Hangfire;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ZStack.Hangfire;

/// <summary>按宿主配置 Hangfire。客户端、周期登记和执行服务器分别启用。</summary>
public static class HangfireExtensions
{
    /// <summary>注册唯一的存储工厂、IBackgroundJobClient 和 IRecurringJobManager。由宿主管理存储的生命周期。</summary>
    public static IServiceCollection AddZStackHangfire(this IServiceCollection services,
        Func<IServiceProvider, JobStorage> storageFactory, IConfigurationSection? section = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(storageFactory);
        if (services.Any(d => !d.IsKeyedService && (d.ServiceType == typeof(JobStorage) ||
            d.ServiceType == typeof(IBackgroundJobClient) || d.ServiceType == typeof(IRecurringJobManager) ||
            d.ServiceType == typeof(IBackgroundJobClientV2) || d.ServiceType == typeof(IRecurringJobManagerV2) ||
            d.ServiceType == typeof(IGlobalConfiguration))))
        {
            throw new InvalidOperationException("同一宿主只能配置一套 Hangfire 存储与客户端。");
        }

        var options = services.AddOptions<HangfireOptions>();
        if (section is not null)
        {
            options.Configure(value => value.Bind(section));
        }
        options.Validate(o => o.ValidRetry(), "重试次数必须非负。自定义延迟应与次数一致，单位为非负秒数。")
            .Validate(o => o.Server is not null && o.Server.Valid(),
                "Hangfire:Server 需要有效的服务器名、正线程数、正时间间隔和唯一队列，ServerTimeout 须超过心跳间隔。")
            .ValidateOnStart();
        services.TryAddSingleton<IOptions<HangfireOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptionsMonitor<HangfireOptions>>().CurrentValue));

        services.AddSingleton(sp =>
        {
            _ = sp.GetRequiredService<IOptions<HangfireOptions>>().Value;
            return storageFactory(sp) ?? throw new InvalidOperationException("Hangfire 存储工厂未返回实例。");
        });
        services.AddScoped<JobExecution>();
        services.TryAddScoped(sp => sp.GetRequiredService<JobExecution>().Context
            ?? throw new InvalidOperationException("只能在 Hangfire 任务作用域内获取 PerformContext。"));
        services.AddSingleton<HangfireRuntime>();
        services.AddSingleton<IBackgroundJobClientV2>(sp =>
        {
            var runtime = sp.GetRequiredService<HangfireRuntime>();
            return new BackgroundJobClient(runtime.Storage, runtime.Filters);
        });
        services.AddSingleton<IBackgroundJobClient>(sp => sp.GetRequiredService<IBackgroundJobClientV2>());
        services.AddSingleton<IRecurringJobManagerV2>(sp =>
        {
            var runtime = sp.GetRequiredService<HangfireRuntime>();
            return new RecurringJobManager(runtime.Storage, runtime.Filters);
        });
        services.AddSingleton<IRecurringJobManager>(sp => sp.GetRequiredService<IRecurringJobManagerV2>());
        return services;
    }

    /// <summary>启用当前宿主的执行服务器。重复调用只启动一台。</summary>
    public static IServiceCollection AddZStackHangfireServer(this IServiceCollection services)
    {
        RequireHangfire(services);
        services.TryAddSingleton<ServerRegistration>();
        return services.AddHostedService<HangfireHostedService>();
    }

    /// <summary>将具体执行类型按作用域注册，适合立即、延迟任务及只负责执行的节点。</summary>
    public static IServiceCollection AddZStackJob<TJob>(this IServiceCollection services)
        where TJob : class, IHangfireJob
    {
        RequireHangfire(services);
        if (typeof(TJob).IsAbstract || services.Any(d => !d.IsKeyedService && d.ServiceType == typeof(TJob) &&
            d.Lifetime != ServiceLifetime.Scoped))
        {
            throw new InvalidOperationException($"{typeof(TJob).Name} 必须是按作用域注册的具体任务类型。");
        }
        services.TryAddScoped<TJob>();
        return services;
    }

    /// <summary>登记一个周期任务并注册其执行类型。宿主启动时按 ID 更新定义，无需在本机运行执行服务器。</summary>
    public static IServiceCollection AddZStackRecurringJob<TJob>(this IServiceCollection services,
        string jobId, string cron, TimeZoneInfo timeZone, string queue = "default")
        where TJob : class, IHangfireJob
    {
        RequireHangfire(services);
        var definition = RecurringDefinition.Create<TJob>(jobId, cron, timeZone, queue);
        if (services.Any(d => !d.IsKeyedService && d.ImplementationInstance is RecurringDefinition existing &&
            string.Equals(existing.JobId, jobId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"周期任务 ID 重复登记，{jobId}。");
        }

        services.AddZStackJob<TJob>();
        services.AddSingleton(definition);
        return services.AddHostedService<HangfireHostedService>();
    }

    private static void RequireHangfire(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => d.ServiceType == typeof(HangfireRuntime)))
        {
            throw new InvalidOperationException("请先通过 AddZStackHangfire 选择存储。");
        }
    }
}
