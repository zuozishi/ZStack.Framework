# ZStack.Hangfire

用于 .NET 10 和 .NET 11 通用宿主。应用选择一种 `JobStorage`，按进程职责启用客户端、周期登记和执行服务器。核心包不依赖 ASP.NET Core、具体存储、SqlSugar 或其他 ZStack 包。

## 最小示例

安装 `ZStack.Hangfire`、`Microsoft.Extensions.Hosting` 和 `Hangfire.InMemory`。在本地运行时使用进程内存，退出后任务消失。

```csharp
using Hangfire;
using Hangfire.InMemory;
using Hangfire.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZStack.Hangfire;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddZStackHangfire(_ => new InMemoryStorage(), builder.Configuration.GetSection("Hangfire"))
    .AddZStackRecurringJob<Heartbeat>("zstack-template-heartbeat", "*/5 * * * *", TimeZoneInfo.Utc)
    .AddZStackHangfireServer();

using var host = builder.Build();
await host.StartAsync();
var client = host.Services.GetRequiredService<IBackgroundJobClient>();
var now = client.EnqueueJob<Heartbeat>();
var later = client.ScheduleJob<Heartbeat>(TimeSpan.FromMinutes(2));
await host.WaitForShutdownAsync();

public sealed class Heartbeat(ILogger<Heartbeat> logger) : IHangfireJob
{
    public Task RunAsync(PerformContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation("心跳任务 {Id}", context.BackgroundJob.Id);
        return Task.CompletedTask;
    }
}
```

## 按职责部署

| 进程 | 调用 | 行为 |
|---|---|---|
| 提交任务的 API | `AddZStackHangfire(factory, section)` | 注册存储、`IBackgroundJobClient` 和 `IRecurringJobManager`，不启动执行器。配置节可省略 |
| 周期登记端 | 再调用 `AddZStackRecurringJob<T>(jobId, cron, timeZone, queue)` | 启动时按 ID 写入或更新定义，自动注册 `T`。同一宿主拒绝重复 ID，启动时不会构造任务 |
| Worker | 再调用 `AddZStackJob<T>()`、`AddZStackHangfireServer()` | 只处理本机配置的队列。已在本机登记周期任务的类型可省略 `AddZStackJob<T>()` |
| 管理站点 | 引用 `ZStack.Hangfire.AspNetCore`，调用 `MapZStackHangfireDashboard` | 由 Web 应用提供身份认证、授权策略和防伪服务 |

提交端和执行端可以共用一个进程。跨进程需要相同的存储位置和可解析的任务类型。至少运行一台服务器才能推进延迟和周期调度。只让一个版本维护周期定义，移除代码中的登记不会删除已持久化的定义。

- 每次尝试都从新作用域解析具体类型，结束时等待异步释放。缺少注册会记为失败。将取消令牌传递给业务 I/O，按可能重复执行设计幂等性。关闭自动重试仍需处理意外中断后的重新投递。
- 立即和延迟方法返回任务 ID。过滤器取消创建时可返回 `null`。带业务参数的方法可直接使用原生 `IBackgroundJobClient.Enqueue<T>(...)` 或 `Schedule<T>(...)`，并在执行节点按作用域注册 `T`。避免将密码、令牌和完整业务对象写入任务参数。
- 非默认队列要求存储支持 Hangfire 1.8 的 `Job.Queue`。队列名使用小写英文字母、数字、`_` 和 `-`。周期表达式接受五段或带秒的六段，运行精度受调度器轮询影响。所有节点需要能解析登记的时区 ID。
- 使用注入的客户端和 `IRecurringJobManagerV2.TriggerJob(id)`。每个宿主独立持有存储、过滤器和激活器。避免混用 `AddHangfire`、静态 `BackgroundJob`、`RecurringJob` 或全局 `Use...Storage`。

## 任务进度

需要原生进度条时引用 [ZStack.Hangfire.Console](../ZStack.Hangfire.Console/README.md)，在 `AddZStackHangfire` 后调用 `AddZStackHangfireConsole()`。在任务构造函数中注入 `IProgressBarFactory`，或在 `RunAsync` 中调用 `context.WriteProgressBar()`。仅在执行端和需要展示进度的管理站点启用即可。

## 配置

```json
{
  "Hangfire": {
    "RetryAttempts": 2,
    "RetryDelaysInSeconds": [1, 5],
    "Server": {
      "WorkerCount": 2,
      "Queues": ["default", "mail"],
      "SchedulePollingInterval": "00:00:05",
      "CancellationCheckInterval": "00:00:02",
      "ShutdownTimeout": "00:00:15"
    }
  }
}
```

`RetryAttempts` 默认 10 次，设为 0 关闭自动重试。默认使用 Hangfire 退避策略，自定义延迟时每次重试对应一个非负秒数。默认仅监听 `default`，线程数为处理器数量的五倍，最多 20 个。可设置 `ServerName`、`StopTimeout`、`HeartbeatInterval`、`ServerCheckInterval` 和 `ServerTimeout`，失联超时应大于心跳间隔。间隔以正的 `TimeSpan` 表示。配置在启动时校验，调整后重启生效。

## 持久化存储

每个宿主只注册一次任务存储。下列片段分别替换内存存储的注册。应用从机密配置中读取连接串，独立管理凭证、连接生存期和结构初始化权限。

### SQL Server

安装 `ZStack.Hangfire.SqlServer`，使用已准备好的任务表。连接串需明确指定服务器和数据库。自动建表默认关闭。

```csharp
using Microsoft.Extensions.Configuration;
using ZStack.Hangfire.SqlServer;

var connection = builder.Configuration.GetConnectionString("JobsSqlServer")
    ?? throw new InvalidOperationException("缺少 JobsSqlServer 连接串");
builder.Services.AddZStackHangfireSqlServer(connection, builder.Configuration.GetSection("Hangfire"),
    options => options.SchemaName = "orders_jobs");
```

执行节点接着注册任务并启用服务器。进度条和管理站点与其他存储共用同一套 API。初始化和升级见 `ZStack.Hangfire.SqlServer` 包说明。

### Redis

引用 `Hangfire.Redis.StackExchange`，示例验证版本为 1.14.0。由容器持有 `StackExchange.Redis.IConnectionMultiplexer`。

```csharp
using Hangfire.Redis.StackExchange;
using StackExchange.Redis;

var redis = builder.Configuration.GetConnectionString("JobsRedis")
    ?? throw new InvalidOperationException("缺少 JobsRedis 连接串");
builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redis));
builder.Services.AddZStackHangfire(sp =>
    new RedisStorage(sp.GetRequiredService<IConnectionMultiplexer>(),
        new RedisStorageOptions { Db = 0, Prefix = "orders:jobs:" }),
    builder.Configuration.GetSection("Hangfire"));
```

同一组生产者与执行器须使用相同 DB 和前缀。按环境隔离键空间，持久性取决于 Redis 的持久化与淘汰配置。

### PostgreSQL

引用 `Hangfire.PostgreSql`，示例验证版本为 1.21.1，配合 `Npgsql` 10.0.3。示例使用预先准备好的 Schema，专用测试库可显式允许初始化。

```csharp
using Hangfire.PostgreSql;
using Hangfire.PostgreSql.Factories;

var postgres = builder.Configuration.GetConnectionString("JobsPostgres")
    ?? throw new InvalidOperationException("缺少 JobsPostgres 连接串");
builder.Services.AddZStackHangfire(_ =>
{
    var options = new PostgreSqlStorageOptions
    {
        SchemaName = "orders_jobs",
        PrepareSchemaIfNecessary = false
    };
    return new PostgreSqlStorage(new NpgsqlConnectionFactory(postgres, options), options);
}, builder.Configuration.GetSection("Hangfire"));
```

连接串扩展方法需引入 `Microsoft.Extensions.Configuration`。存储的 Schema 及其升级由该存储适配器和应用运维流程负责。
