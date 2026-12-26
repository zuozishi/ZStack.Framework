# ZStack.OpenTelemetry

为 .NET 10 和 .NET 11 的 Console、Worker 或 Web 宿主启用指标和链路追踪。通用包不依赖 ASP.NET Core。仅引用包不会启动采集。

## 注册

```csharp
using Microsoft.Extensions.Hosting;
using ZStack.OpenTelemetry;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddZStackOpenTelemetry(builder.Configuration);
using var host = builder.Build();
await host.RunAsync();
```

先加载配置，在注册业务后台服务前调用一次。传入宿主根配置，以便同时读取 `OpenTelemetry` 和 `OTEL_*`。返回原生 `IOpenTelemetryBuilder`，可在同一注册链上继续调用 `WithTracing` 或 `WithMetrics`。Web 入站请求另加 `ZStack.OpenTelemetry.AspNetCore`。

```json
{
  "OpenTelemetry": {
    "ServiceName": "orders",
    "ServiceNameSpace": "sales",
    "ServiceVersion": "1.0.0",
    "SamplingRatio": 0.25,
    "Metrics": ["Orders.Meter"],
    "Traces": ["Orders.Checkout"]
  }
}
```

- `OTEL_SERVICE_NAME` 优先于 `ServiceName`，未配置时使用宿主应用名。版本回退到入口程序集版本。指标和追踪共用本次注册的实例标识。
- 默认订阅 `ZStack.Caching` 的 Meter 和 ActivitySource。通用缓存只报告后端、操作和结果，不采集缓存键值、前缀或连接。
- 默认订阅 `ZStack.Diagnostics` 计时跨度。应用按需引入计时包，使用固定操作名。跨度保留父级上下文，附加 `zstack.elapsed_ms` 和 `zstack.result`。
- `SamplingRatio` 控制根追踪的采样比例，范围为 0 到 1，默认 1。子跨度遵循父级的采样决定。指标独立于追踪采样。
- 已启用 .NET 运行时、HttpClient 指标和 HttpClient 追踪。内置订阅 `SqlSugar`、`ZStack.Messaging.EasyNetQ`、`ZStack.Hangfire` 追踪源。`Metrics` 和 `Traces` 分别添加精确的 Meter 和 ActivitySource 名称，不能包含通配符或重复项。
- 默认订阅 `ZStack.QingTui`、`ZStack.QingTui.Redis` 和 `ZStack.QingTui.AspNetCore`。可从 `QingTui.Callback` 跟踪同一请求内的业务调用、凭据续期及出站 HTTP 请求。
- 配置在注册时校验，未知字段和非法配置会被拒绝。修改后重启生效。

## 导出

默认无网络导出。通过宿主配置显式提供 `OTEL_EXPORTER_OTLP_ENDPOINT` 后才为指标和追踪注册 OTLP 导出器。不会自动导出应用日志。

| `OTEL_EXPORTER_OTLP_PROTOCOL` | 接收基址示例 | 行为 |
|---|---|---|
| `grpc`，默认 | `http://127.0.0.1:4317` | 仅根路径，接收端须支持 HTTP/2 |
| `http/protobuf` | `http://127.0.0.1:4318` | 自动追加 `/v1/traces` 和 `/v1/metrics`，可在基址中指定代理前缀 |

使用 HTTP(S) 基址，禁止在地址中放置凭据、查询参数或片段。不要重复附加信号路径。需要自定义导出器时保持通用基址为空，通过返回的构建器单独注册。两个信号按 [OTLP 规范](https://opentelemetry.io/docs/specs/otel/protocol/exporter/) 和 [OpenTelemetry .NET 导出器](https://github.com/open-telemetry/opentelemetry-dotnet/blob/main/src/OpenTelemetry.Exporter.OpenTelemetryProtocol/README.md) 配置。

自动采集的 HTTP 跨度只保留方法、路由模板、状态码、协议、方案和错误类型等字段。自定义跨度、指标、资源属性和其他采集器仍由应用负责脱敏。进程内同名 ActivitySource、Meter 及平台诊断源可能被多个提供程序同时订阅。需要严格隔离时使用不同进程。
