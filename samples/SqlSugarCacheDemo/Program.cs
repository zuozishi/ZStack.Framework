using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SqlSugar;
using ZStack.Caching;
using ZStack.Caching.Redis;
using ZStack.Serialization.Json;
using ZStack.SqlSugar;
using ZStack.SqlSugar.Caching;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    DisableDefaults = true,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
builder.Services.AddZStackSqlSugar(builder.Configuration.GetRequiredSection("DbConnection"));

var port = Environment.GetEnvironmentVariable("ZSTACK_TEST_CACHE_REDIS_PORT");
var redis = args.Contains("--redis", StringComparer.Ordinal);
if (redis)
{
    if (!ushort.TryParse(port, out var number) || number == 0)
    {
        throw new InvalidOperationException("请指定本机专用 Redis 测试端口。");
    }
    builder.Services.AddZStackRedisCache($"127.0.0.1:{number},defaultDatabase=11", configure: ConfigureCache);
}
else
{
    builder.Services.AddZStackMemoryCache(configure: ConfigureCache);
}
builder.Services.AddZStackSqlSugarQueryCache("orders-v1");

using var host = builder.Build();
await host.StartAsync();
try
{
    // 只计数，不记录 SQL 和参数。三次查询各自创建独立的作用域。
    var commands = 0;
    using var listener = new ActivityListener
    {
        ShouldListenTo = source => source.Name == "SqlSugar",
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        ActivityStopped = activity =>
        {
            if (activity.OperationName == "SqlSugar.Command")
            {
                Interlocked.Increment(ref commands);
            }
        }
    };
    ActivitySource.AddActivityListener(listener);
    async Task<Order> ReadAsync(bool invalidate = false)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        if (invalidate)
        {
            // 写入场景应在事务成功提交之后调用。
            await db.InvalidateQueryCacheAsync();
        }
        return (await db.SqlQueryable<Order>("SELECT 7 AS Id, 'paid' AS Status, '1970-01-01 00:00:01' AS PaidAt")
            .WithCache(60).ToListAsync()).Single();
    }

    var first = await ReadAsync();
    first.Status = "modified";
    var cached = await ReadAsync();
    if (commands != 1 || cached.Status != "paid" || cached.PaidAt.Kind != DateTimeKind.Utc ||
        cached.PaidAt != DateTime.UnixEpoch.AddSeconds(1))
    {
        throw new InvalidOperationException("跨作用域查询缓存未命中或对象未隔离。");
    }
    var fresh = await ReadAsync(invalidate: true);
    if (commands != 2 || fresh.Id != cached.Id || fresh.Status != cached.Status)
    {
        throw new InvalidOperationException("失效后未重新读取 SQLite。");
    }
    Console.WriteLine($"SqlSugarCacheDemo | {(redis ? "Redis" : "Memory")} queries=3 commands={commands} order={fresh.Id}");
}
finally
{
    await host.StopAsync();
}

static void ConfigureCache(CacheOptions options)
{
    options.Prefix = $"query-demo-{Guid.NewGuid():N}";
    options.Json.UseZStackJson(json =>
    {
        // 本示例中 SQLite 返回的无偏移时间均表示 UTC。
        json.UnspecifiedTimeZone = TimeZoneInfo.Utc;
        json.UnixTimeUnit = UnixTimeUnit.Milliseconds;
    });
}

public sealed class Order
{
    public int Id { get; set; }
    public string Status { get; set; } = "";
    public DateTime PaidAt { get; set; }
}
