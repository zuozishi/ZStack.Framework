# ZStack.OpenTelemetry.AspNetCore

为 .NET 10 和 .NET 11 Web 应用启用 ASP.NET Core 入站请求追踪和指标。包含 `ZStack.OpenTelemetry` 通用包。应用保留路由、中间件和日志提供程序的控制权。

```csharp
using ZStack.OpenTelemetry;
using ZStack.OpenTelemetry.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddZStackOpenTelemetry(builder.Configuration)
    .AddZStackAspNetCoreInstrumentation();

var app = builder.Build();
app.MapGet("/api/health", () => Results.Ok());
await app.RunAsync();
```

服务名称、采样、订阅和 OTLP 目标按 `ZStack.OpenTelemetry` 配置。默认无网络导出。此扩展不映射任何管理端点，也不自动记录异常消息、请求体或堆栈。HTTP 追踪保留路由模板，过滤原始 URL、路径值和查询参数。使用应用自定义采集器时另行验证导出内容。

Console 和 Worker 仅引用通用包即可。Web 模板可用 `dotnet new zstack-webapi -n Orders.Api --opentelemetry` 生成示例，运行后访问 `/api/examples/telemetry`。
