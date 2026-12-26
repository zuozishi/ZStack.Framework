#if (Hangfire)
using Hangfire;
#endif
#if (Hangfire || EnableQingTui || CacheRedis)
using Microsoft.Extensions.Configuration;
#endif
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
#if (CacheMemory || CacheRedis)
using ZStack.Caching;
#endif
#if (CacheRedis)
using ZStack.Caching.Redis;
#endif
using ZStack.Configuration;
#if (UseSerilog)
using ZStack.Logging.Serilog;
#endif
#if (HangfireSerilog)
using ZStack.Hangfire.Serilog;
#endif
#if (EnableOpenTelemetry)
using System.Diagnostics;
using System.Diagnostics.Metrics;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using ZStack.OpenTelemetry;
#endif
#if (EnableQingTui)
using ZStack.QingTui;
#if (CacheRedis)
using ZStack.QingTui.Redis;
#endif
#endif

#if (UseSerilog)
if (Console.IsOutputRedirected)
{
    Console.OutputEncoding = new System.Text.UTF8Encoding(false);
}
#endif
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.AddZStackDirectoryDefaults();
#if (HangfireSerilog)
builder.Services.AddZStackSerilog(builder.Configuration, (sp, sinks) => sinks.ZStackHangfire(sp));
#elif (UseSerilog)
builder.Services.AddZStackSerilog(builder.Configuration);
#endif
#if (CacheRedis)
builder.Services.AddZStackRedisCache(builder.Configuration.GetConnectionString("Cache")
    ?? throw new InvalidOperationException("请提供 ConnectionStrings__Cache 和 Cache__Prefix。"),
    builder.Configuration.GetSection("Cache"));
#elif (CacheMemory)
builder.Services.AddZStackMemoryCache(builder.Configuration.GetSection("Cache"));
#endif
#if (EnableOpenTelemetry)
const string sourceName = "ZStackConsoleApp.Import";
builder.Services.AddZStackOpenTelemetry(builder.Configuration)
    .WithTracing(t => t.AddSource(sourceName))
    .WithMetrics(m => m.AddMeter(sourceName));
#endif
builder.Services.AddOptions<ImportOptions>()
    .BindConfiguration("Import")
    .Validate(o => o.BatchSize is > 0 and <= 1000, "Import:BatchSize 必须介于 1 和 1000 之间。")
    .ValidateOnStart();

#if (EnableQingTui)
var qingTui = builder.Configuration.GetSection("QingTuiClient");
if (qingTui.Exists())
{
    builder.Services.AddZStackQingTui(qingTui);
#if (CacheRedis)
    var key = builder.Configuration["QingTuiCache:Key"]
        ?? throw new InvalidOperationException("请通过 QingTuiCache__Key 提供轻推凭据加密密钥。");
    builder.Services.AddZStackQingTuiRedis(Convert.FromBase64String(key));
#endif
}
#endif
#if (Hangfire)
builder.Services.AddBackgroundJobs(builder.Configuration);
#endif
using var host = builder.Build();
try
{
    await host.StartAsync();
}
catch (OptionsValidationException)
{
    return 1;
}

#if (Hangfire)
if (!builder.Configuration.GetValue<bool>("Jobs:RunOnce"))
{
    await host.WaitForShutdownAsync();
    return 0;
}
#endif

try
{
#if (Hangfire)
    var manager = host.Services.GetRequiredService<IRecurringJobManagerV2>();
    var id = manager.TriggerJob(BackgroundJobs.HeartbeatId);
    using var connection = manager.Storage.GetConnection();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (connection.GetStateData(id)?.Name != "Succeeded")
    {
        await Task.Delay(100, timeout.Token);
    }
    host.Services.GetRequiredService<ILogger<Program>>().LogInformation("Heartbeat {JobId} Succeeded", id);
#else
    var options = host.Services.GetRequiredService<IOptions<ImportOptions>>().Value;
#if (EnableOpenTelemetry)
    using var source = new ActivitySource(sourceName);
    using var meter = new Meter(sourceName);
    using var activity = source.StartActivity("import.batch");
    meter.CreateCounter<long>("import.batches").Add(1);
#endif
    var log = host.Services.GetRequiredService<ILogger<Program>>();
#if (CacheMemory || CacheRedis)
    var cache = host.Services.GetRequiredService<IZStackCache>();
    var generatedAt = await cache.GetOrCreateAsync("example:import:generated-at", _ => Task.FromResult(DateTimeOffset.UtcNow));
    log.LogInformation("缓存生成时间 {GeneratedAt}", generatedAt);
#endif
    log.LogInformation("每批处理 {BatchSize} 条记录", options.BatchSize);
#endif
    return 0;
}
finally
{
    await host.StopAsync();
}

internal sealed class ImportOptions
{
    public int BatchSize { get; set; }
}
