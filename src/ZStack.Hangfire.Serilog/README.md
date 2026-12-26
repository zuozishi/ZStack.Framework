# ZStack.Hangfire.Serilog

把当前任务执行期间的 Serilog 日志同步写入该次执行的 Hangfire.Console 记录。仅在 Worker 安装本包。它引用 `ZStack.Hangfire.Console` 和 `Serilog`，不会替换应用日志提供程序或修改静态 `Log.Logger`。

使用 `ZStack.Logging.Serilog` 的应用可在注册任务存储和 `AddZStackHangfireSerilog()` 后调用 `builder.Services.AddZStackSerilog(builder.Configuration, (sp, sinks) => sinks.ZStackHangfire(sp))`。任务控制台和普通日志共用脱敏后的事件，省略下方的 `AddSerilog` 注册。

## 通用宿主

以下示例另需 `Microsoft.Extensions.Hosting`、`Serilog.Extensions.Hosting` 和 `Hangfire.InMemory`。可按需换成 Redis、PostgreSQL 或 SQL Server。

```csharp
using Hangfire.InMemory;
using Hangfire.Server;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using ZStack.Hangfire;
using ZStack.Hangfire.Serilog;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddZStackHangfire(_ => new InMemoryStorage())
    .AddZStackHangfireSerilog()
    .AddZStackRecurringJob<Heartbeat>("orders-heartbeat", "*/5 * * * *", TimeZoneInfo.Utc)
    .AddZStackHangfireServer();
builder.Services.AddSerilog((sp, log) => log.WriteTo.ZStackHangfire(sp),
    preserveStaticLogger: true, writeToProviders: true);

using var host = builder.Build();
await host.RunAsync();

public sealed class Heartbeat(ILogger<Heartbeat> logger) : IHangfireJob
{
    public Task RunAsync(PerformContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation("心跳任务 {JobId}", context.BackgroundJob.Id);
        return Task.CompletedTask;
    }
}
```

- `AddZStackHangfireSerilog()` 自动启用 `AddZStackHangfireConsole()`。已有 Serilog 管道时，仅向其同步写入配置追加一次 `.WriteTo.ZStackHangfire(sp)`。使用当前宿主提供的 `IServiceProvider`。
- 默认从 `Information` 开始，可用 `.WriteTo.ZStackHangfire(sp, Serilog.Events.LogEventLevel.Warning)` 提高阈值。日志还受 Serilog 上游最小级别限制。调用 `ILogger<T>` 时需要使用接入该管道的日志提供程序。
- 只转发级别和渲染后的消息。未出现在消息中的结构化属性和异常堆栈不会自动附加。消息中包含的值会保存在任务库，避免写入令牌、连接串或敏感业务信息。
- 不同宿主、并发任务与重试尝试分别记录。应用启动和任务结束后的日志不会转发。不要把此接收器放入异步批量写入器，任务结束时上下文随即关闭。其他日志输出可独立配置。
- 要在管理站点查看记录，使用同一存储并启用 `AddZStackHangfireConsole()` 和受授权策略保护的 Dashboard。
