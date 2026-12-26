# ZStack.Hangfire.Console

为 .NET 10 和 .NET 11 的 ZStack.Hangfire 任务启用原生 Hangfire.Console 进度条。沿用 `Hangfire.Console.Extensions.IProgressBarFactory`，支持 `PerformContext.WriteProgressBar`、`WriteLine` 和 `WithProgress`。不引入 ASP.NET Core、Serilog 或具体存储。

## 在执行端启用

安装 `ZStack.Hangfire.Console`、`Microsoft.Extensions.Hosting` 和应用选择的存储包。以下示例使用 `Hangfire.InMemory`。

```csharp
using Hangfire;
using Hangfire.Console;
using Hangfire.Console.Extensions;
using Hangfire.InMemory;
using Hangfire.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ZStack.Hangfire;
using ZStack.Hangfire.Console;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddZStackHangfire(_ => new InMemoryStorage(), builder.Configuration.GetSection("Hangfire"))
    .AddZStackHangfireConsole()
    .AddZStackJob<AuditJob>()
    .AddZStackHangfireServer();

using var host = builder.Build();
await host.StartAsync();
var id = host.Services.GetRequiredService<IBackgroundJobClient>().EnqueueJob<AuditJob>();
await host.WaitForShutdownAsync();

public sealed class AuditJob(IProgressBarFactory bars) : IHangfireJob
{
    public Task RunAsync(PerformContext context, CancellationToken cancellationToken)
    {
        var progress = bars.Create("队列检查");
        var queues = context.Storage.GetMonitoringApi().Queues();
        for (var i = 0; i < queues.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            context.WriteLine("队列 {0}，待处理 {1}", queues[i].Name, queues[i].Length);
            progress.SetValue((i + 1) * 100d / queues.Count);
        }
        if (queues.Count == 0)
        {
            progress.SetValue(100);
        }
        return Task.CompletedTask;
    }
}
```

- 旧版 `ProgressBarFactory.Create("导入")` 改为构造函数注入同一接口，在 `RunAsync` 中调用 `bars.Create("导入")`。进度值单位为百分比。需要小数时使用 `context.WriteProgressBar("导入", digits: 1)`，再调用 `bar.SetValue(12.5)`。
- 进度条属于**一次执行尝试**。重试重新创建任务作用域，之前的进度留在对应的处理记录里。不要把工厂或进度条缓存到单例中，结束前等待所有写入完成。
- 可用 `foreach (var row in rows.WithProgress(bar))` 跟踪集合遍历。长批次按阶段或百分比更新，避免每行都写入存储。取消或失败时保留最后完成的进度。
- 仅投递的进程通常不需要安装此包。仅引用包或提供配置不会启动服务器。调用 `AddZStackHangfireConsole()` 多次只注册一次。不要混用 `AddHangfireConsoleExtensions()` 或 `UseConsole()`。

## 在管理站点查看

安装 `ZStack.Hangfire.AspNetCore` 和 `ZStack.Hangfire.Console`。Web 应用先提供身份认证方案、授权策略和防伪服务。使用与 Worker 相同的持久化存储、数据库和前缀或 Schema。内存存储只适合单进程演示。

```csharp
using ZStack.Hangfire.AspNetCore;
using ZStack.Hangfire.Console;

// 已在此宿主调用 AddZStackHangfire 或 AddZStackHangfireSqlServer，并注册身份认证方案。
builder.Services.AddZStackHangfireConsole();
builder.Services.AddAntiforgery();
builder.Services.AddAuthorization(options =>
    options.AddPolicy("Jobs.Read", policy => policy.RequireAuthenticatedUser().RequireRole("JobReader")));

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapZStackHangfireDashboard("Jobs.Read", "/ops/jobs");
app.Run();
```

打开 `/ops/jobs`，可在执行中列表查看实时进度，进入任务详情查看每次执行的进度和输出。默认只读列表从同源详情链接识别任务，沿用原生轮询和防伪机制，无需启用批量操作。页面和进度查询受同一个授权策略保护。避免把凭证或敏感业务数据写进进度名称和日志。

[上游插件](https://github.com/IdentityStream/Hangfire.Console/blob/39b9ab1a28db61afde717eed729eb2f875422bdf/src/Hangfire.Console/GlobalConfigurationExtensions.cs)在进程内共享 Dashboard 路由、前端资源和历史渲染器。首次映射启用了进度条的管理页时，会安装这套全局资源和原生过滤器。同进程其他 Hangfire 管理页会共享展示能力，颜色和轮询设置须一致。需要不同界面设置时，请使用不同 Web 进程。每个站点仍使用自己的存储、路径和权限。

## 可选配置

```json
{
  "Hangfire": {
    "Console": {
      "FollowJobRetentionPolicy": true,
      "ExpireIn": "1.00:00:00",
      "PollInterval": 1000,
      "BackgroundColor": "#0d3163",
      "TextColor": "#ffffff",
      "TimestampColor": "#00aad7"
    }
  }
}
```

以上为默认值。`FollowJobRetentionPolicy` 为 `false` 时，按 `ExpireIn` 保留控制台记录，最短一分钟。`PollInterval` 以毫秒计，最小 100。颜色使用六位十六进制值。未知字段或非法设置会触发配置校验。进度条不需要写入 Serilog，也不会自动把应用日志转发到管理页面。 如需转发当前任务的日志，请单独引用 `ZStack.Hangfire.Serilog` 并配置写入目标。

Worker 使用宿主自己的过滤器集合。上游 2.0.0 没有公开独立注册过滤器的入口，适配层按类型名调用两个内部类型的公开构造函数。因此固定使用 `IdentityStream.Hangfire.Console` 2.0.0，只读列表还依赖插件的前端轮询接口。升级需复核任务执行、重试、过期、只读列表和详情页。
