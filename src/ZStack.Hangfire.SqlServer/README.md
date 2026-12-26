# ZStack.Hangfire.SqlServer

在 .NET 10 和 .NET 11 上用 SQL Server 持久化 Hangfire 任务。安装本包会引入 `ZStack.Hangfire`、`Hangfire.SqlServer` 和 `Microsoft.Data.SqlClient`。客户端、周期定义和执行服务器都使用宿主自己的存储。

## 接入

应用从机密配置或 `ConnectionStrings__JobsSqlServer` 读取连接串，明确指定 `Server` 和 `Database`。下面的控制台示例还需引用 `Microsoft.Extensions.Hosting`，在预先准备好的 `orders_jobs` Schema 中登记并执行一个周期任务。

```csharp
using Hangfire.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZStack.Hangfire;
using ZStack.Hangfire.SqlServer;

var builder = Host.CreateApplicationBuilder(args);
var connection = builder.Configuration.GetConnectionString("JobsSqlServer")
    ?? throw new InvalidOperationException("缺少 JobsSqlServer 连接串。");

builder.Services.AddZStackHangfireSqlServer(connection, builder.Configuration.GetSection("Hangfire"),
        options => options.SchemaName = "orders_jobs")
    .AddZStackRecurringJob<Heartbeat>("orders-heartbeat", "*/5 * * * *", TimeZoneInfo.Utc)
    .AddZStackHangfireServer();

using var host = builder.Build();
await host.RunAsync();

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

- `AddZStackHangfireSqlServer` 已完成 `AddZStackHangfire` 注册。同一宿主只能注册一次存储。避免再调用全局 `UseSqlServerStorage`。
- 提交端可只注册存储。独立 Worker 通过 `AddZStackJob<T>()` 注册任务，并调用 `AddZStackHangfireServer()`。同一组宿主应使用相同的库、Schema、任务类型和队列。
- 需要进度条时，执行端与管理站点另装 `ZStack.Hangfire.Console`，在注册存储后调用 `AddZStackHangfireConsole()`。Web 站点再通过 `ZStack.Hangfire.AspNetCore` 显式映射授权管理页。
- `Hangfire` 配置节继续管理重试、Worker 和控制台。SQL Server 专用设置通过 `Action<SqlServerStorageOptions>` 配置。默认使用 `Microsoft.Data.SqlClient.SqlClientFactory.Instance`。

## 初始化和升级

数据库须先创建。默认使用原生 Schema 名 `HangFire`，本包默认关闭自动建表。Schema 名支持 1 到 128 个字母、数字、下划线或连字符。

对于新建的专用库，可以在初始化节点显式开启建表。首次解析存储时，[Hangfire.SqlServer](https://docs.hangfire.io/en/latest/configuration/using-sql-server.html) 会使用连接用户的权限安装任务表。

```csharp
builder.Services.AddZStackHangfireSqlServer(connection, builder.Configuration.GetSection("Hangfire"), options =>
{
    options.SchemaName = "orders_jobs";
    options.PrepareSchemaIfNecessary = true;
});
```

生产环境可由部署流程审核并执行对应版本的原生安装脚本，日常运行恢复 `PrepareSchemaIfNecessary = false`。不要把任务表交给业务实体的 CodeFirst 管理。变更库或 Schema 前先处理在途作业、延迟任务和周期定义，切换连接不会自动搬迁历史任务。
