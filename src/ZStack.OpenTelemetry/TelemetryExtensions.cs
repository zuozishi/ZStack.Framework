using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace ZStack.OpenTelemetry;

/// <summary>显式启用通用宿主的指标和追踪。日志提供程序由应用选择。</summary>
public static class TelemetryExtensions
{
    /// <summary>从根配置读取 OpenTelemetry 和 OTEL_*，返回同一宿主的原生构建器。</summary>
    public static IOpenTelemetryBuilder AddZStackOpenTelemetry(this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration is IConfigurationSection)
        {
            throw new ArgumentException("请传入宿主的根配置，以便读取 OTEL_* 设置。", nameof(configuration));
        }
        if (services.Any(d => d.ServiceType == typeof(TelemetrySettings)))
        {
            throw new InvalidOperationException("同一宿主只能启用一次 ZStack OpenTelemetry。");
        }

        // 导出目标和订阅列表在注册时一次性验证，运行中不接受配置重载改变遥测去向。
        var settings = TelemetrySettings.Read(configuration);
        services.AddSingleton(settings);
        return services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddDetector(provider =>
                new ServiceIdentity(settings, provider.GetService<IHostEnvironment>())))
            .WithTracing(traces =>
            {
                traces.SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(settings.SamplingRatio)))
                    .AddHttpClientInstrumentation()
                    .AddSource("SqlSugar", "ZStack.Messaging.EasyNetQ", "ZStack.Hangfire", "ZStack.Caching")
                    .AddSource("ZStack.Diagnostics")
                    .AddSource("ZStack.QingTui", "ZStack.QingTui.Redis", "ZStack.QingTui.AspNetCore")
                    .AddProcessor(new HttpPrivacyProcessor());
                if (settings.Traces.Length > 0)
                {
                    traces.AddSource(settings.Traces);
                }
                if (settings.Destination is { } destination)
                {
                    traces.AddOtlpExporter("ZStack.Traces", o => destination.Configure(o, "traces"));
                }
            })
            .WithMetrics(metrics =>
            {
                metrics.AddRuntimeInstrumentation().AddHttpClientInstrumentation().AddMeter("ZStack.Caching");
                if (settings.Metrics.Length > 0)
                {
                    metrics.AddMeter(settings.Metrics);
                }
                if (settings.Destination is { } destination)
                {
                    metrics.AddOtlpExporter("ZStack.Metrics", o => destination.Configure(o, "metrics"));
                }
            });
    }

    private sealed class ServiceIdentity(TelemetrySettings settings, IHostEnvironment? environment) : IResourceDetector
    {
        public Resource Detect() => ResourceBuilder.CreateEmpty()
            .AddService(settings.ServiceName ?? environment?.ApplicationName ?? AppDomain.CurrentDomain.FriendlyName,
                settings.ServiceNameSpace, settings.ServiceVersion, serviceInstanceId: settings.InstanceId)
            .Build();
    }
}
