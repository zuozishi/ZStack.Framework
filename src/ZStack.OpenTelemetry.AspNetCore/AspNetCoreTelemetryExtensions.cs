using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace ZStack.OpenTelemetry.AspNetCore;

/// <summary>在 Web 宿主中单独启用 ASP.NET Core 入站指标和追踪。</summary>
public static class AspNetCoreTelemetryExtensions
{
    /// <summary>在 AddZStackOpenTelemetry 返回的构建器上调用。默认不复制异常消息与堆栈。</summary>
    public static IOpenTelemetryBuilder AddZStackAspNetCoreInstrumentation(this IOpenTelemetryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithTracing(t => t.AddAspNetCoreInstrumentation(o => o.RecordException = false))
            .WithMetrics(m => m.AddAspNetCoreInstrumentation());
    }
}
