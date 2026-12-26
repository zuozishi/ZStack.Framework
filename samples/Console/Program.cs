#if (EnableYaml)
using ZStack.Configuration.Yaml;
#endif
#if (EnableOptions)
using ZStack.Options;
#endif
#if (EnableJson)
using ZStack.Serialization.Json;
using System.Text.Json;
#endif
#if (EnableSnowflake)
using ZStack.Ids;
#if (EnableSqlSugar)
using ZStack.SqlSugar;
#endif
#endif
#if (Hangfire)
using Hangfire;
#endif
#if (Hangfire || EnableQingTui || CacheRedis || EnableEventBus)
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

#if (EnableYaml)
builder.AddZStackDirectoryDefaultsWithYaml();
#else
builder.AddZStackDirectoryDefaults();
#endif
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
#if (EnableOptions)
builder.Services.AddZStackOptions<ImportOptions>("Import");
#else
builder.Services.AddOptions<ImportOptions>()
    .BindConfiguration("Import")
    .Validate(o => o.BatchSize is > 0 and <= 1000, "Import:BatchSize 必须介于 1 和 1000 之间。")
    .ValidateOnStart();
#endif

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
#if (EnableSnowflake)
if (!int.TryParse(builder.Configuration["Ids:WorkerId"], out var workerId) || workerId is < 0 or > 1023)
{
    Console.Error.WriteLine("请设置唯一的 Ids__WorkerId（0 到 1023）。");
    return 1;
}
builder.Services.AddZStackIds(workerId);
#if (EnableSqlSugar)
builder.Services.AddScoped<SqlSugarLongIdGenerator>(sp =>
{
    var generator = sp.GetRequiredService<IIdGenerator>();
    return _ => generator.NextId();
});
#endif
#endif
#if (EnableSqlSugar)
try
{
    builder.Services.AddOrderDatabase(builder.Configuration);
}
catch (OrderDatabaseException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
#endif
#if (EnableEventBus)
var messagingEnabled = builder.Services.AddOrderMessaging(builder.Configuration);
var publish = builder.Configuration.GetValue<bool>("EventBusDemo:Publish");
var listen = builder.Configuration.GetValue<bool>("EventBusDemo:Listen");
if ((publish || listen) && !messagingEnabled)
{
    Console.Error.WriteLine("请先配置 EventBus 节和连接凭据。");
    return 1;
}
#endif
using var host = builder.Build();
try
{
    await host.StartAsync();
#if (EnableJson)
    var json = new JsonSerializerOptions().UseZStackJson(o => o.UnixTimeUnit = UnixTimeUnit.Milliseconds);
    Console.WriteLine(JsonSerializer.Serialize(new { now = DateTimeOffset.UtcNow }, json));
#endif
#if (EnableSnowflake)
    Console.WriteLine($"Snowflake | id={host.Services.GetRequiredService<IIdGenerator>().NextId()}");
#endif
}
catch (OptionsValidationException)
{
    return 1;
}

#if (EnableSqlSugar || EnableEventBus || Hangfire)
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
#endif
try
{
#if (EnableSqlSugar)
    await using (var scope = host.Services.CreateAsyncScope())
    {
        var database = scope.ServiceProvider.GetRequiredService<OrderDatabase>();
        var result = await database.ReadAsync(lifetime.ApplicationStopping);
        Console.WriteLine($"SqlSugar | provider={result.Provider} value={result.Value}");
    }
#endif
#if (EnableEventBus)
    if (publish)
    {
        var publisher = host.Services.GetRequiredService<OrderPublisher>();
        try
        {
            await publisher.PublishAndWaitAsync(lifetime.ApplicationStopping);
        }
        catch (TimeoutException)
        {
            Console.Error.WriteLine("未在时限内确认演示消息，请检查消费者和队列，核实后再决定是否重试。");
            return 1;
        }
        Console.WriteLine("EventBusDemo | published=1 received=1");
    }
    if (listen)
    {
        await host.WaitForShutdownAsync();
        return 0;
    }
#endif
#if (Hangfire)
    if (!builder.Configuration.GetValue<bool>("Jobs:RunOnce"))
    {
        await host.WaitForShutdownAsync();
        return 0;
    }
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
#if (EnableSqlSugar)
catch (OrderDatabaseException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
#endif
#if (EnableSqlSugar || EnableEventBus)
catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
{
    return 0;
}
#endif
finally
{
#if (EnableEventBus || Hangfire)
    if (!lifetime.ApplicationStopped.IsCancellationRequested)
    {
        await host.StopAsync();
    }
#else
    await host.StopAsync();
#endif
}

internal sealed class ImportOptions
{
#if (EnableOptions)
    [System.ComponentModel.DataAnnotations.Range(1, 1000)]
#endif
    public int BatchSize { get; set; }
}
