using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using ZStack.OpenTelemetry;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

// 演示在本机读取两种信号，不要求 Collector。可另行配置 OTLP 接收端。
var spans = new CheckoutProcessor();
var metrics = new OrderExporter();
builder.Services.AddZStackOpenTelemetry(builder.Configuration)
    .WithTracing(t => t.AddProcessor(spans))
    .WithMetrics(m => m.AddReader(new BaseExportingMetricReader(metrics)));

using var host = builder.Build();
await host.StartAsync();
try
{
    using var source = new ActivitySource("Demo.Checkout");
    using var meter = new Meter("Demo.Checkout");
    var orders = meter.CreateCounter<long>("checkout.orders");
    using (source.StartActivity("checkout.complete"))
    {
        orders.Add(1);
    }
    var tracesOk = host.Services.GetRequiredService<TracerProvider>().ForceFlush(10000);
    var metricsOk = host.Services.GetRequiredService<MeterProvider>().ForceFlush(10000);
    Console.WriteLine($"OpenTelemetryDemo | spans={spans.Count} orders={metrics.Orders}");
    return tracesOk && metricsOk && spans.Count == 1 && metrics.Orders == 1 ? 0 : 1;
}
finally
{
    await host.StopAsync();
}

internal sealed class CheckoutProcessor : BaseProcessor<Activity>
{
    public int Count { get; private set; }

    public override void OnEnd(Activity data)
    {
        if (data.OperationName == "checkout.complete")
        {
            Count++;
        }
    }
}

internal sealed class OrderExporter : BaseExporter<Metric>
{
    public long Orders { get; private set; }

    public override ExportResult Export(in Batch<Metric> batch)
    {
        foreach (var metric in batch)
        {
            if (metric.Name == "checkout.orders")
            {
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    Orders = point.GetSumLong();
                }
            }
        }
        return ExportResult.Success;
    }
}
