# 从旧版 OpenTelemetry 迁移

旧项目从 `ZStack.AspNetCore.OpenTelemetry` 自动加载组件。通用宿主安装 [ZStack.OpenTelemetry](../../src/ZStack.OpenTelemetry/README.md)，Web 只需安装 [ZStack.OpenTelemetry.AspNetCore](../../src/ZStack.OpenTelemetry.AspNetCore/README.md)，它会引入通用包。

## 1. 确定注册位置

在宿主配置加载完成后、业务后台服务注册前执行。不要同时使用旧组件和新包。通用宿主省略 Web 命名空间和最后的 `AddZStackAspNetCoreInstrumentation()`。

```csharp
using ZStack.OpenTelemetry;
using ZStack.OpenTelemetry.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddZStackOpenTelemetry(builder.Configuration)
    .AddZStackAspNetCoreInstrumentation();
```

附加处理器、视图和导出器可在原生构建器上继续配置。同一宿主只登记一次。服务标识和采样策略彼此独立，运行时和同名诊断源使用进程广播，两个不同服务需要隔离采集时分进程运行。

## 2. 核对配置

| 旧配置或行为 | 迁移方法 |
|---|---|
| `OpenTelemetry:ServiceName`、`ServiceNameSpace`、`ServiceVersion` | 原键保留。`OTEL_SERVICE_NAME` 优先于配置节。对照部署环境确认实际服务名和版本 |
| `OpenTelemetry:Metrics`、`Traces` | 使用精确名称数组，分别对应 Meter 和 ActivitySource。移除通配符或重复名称。订阅名称不会创建对应的信号 |
| 业务耗时 | 启用 OpenTelemetry 后已订阅 [ZStack.Diagnostics](Diagnostics.md)。由应用调用 `Measure` 或 `MeasureAsync` 创建跨度，使用固定操作名并根据 `zstack.result` 区分成功、失败和取消 |
| 固定 AlwaysOn | `SamplingRatio` 默认 1，按比例采样根跨度。父级已经决定的采样状态向下传播。0 也会接收采样的上游请求 |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | 保留通用基址。默认 gRPC，选择 `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf` 时自动追加信号路径。不要把凭据放入基址 |
| 日志与异常 | 接入指标和追踪后，应用自行配置日志。默认不向 OTLP 转发日志或自动附加异常内容 |
| `RESTfulResultActivitySource` | 新 Web 层保留 HTTP 原生状态码。按 ASP.NET Core 路由和状态码调整旧报表。若应用仍创建该源，可在 `Traces` 中显式订阅 |

示例见 [appsettings.json](../../samples/OpenTelemetryDemo/appsettings.json) 和 [Schema](../../schemas/opentelemetry.schema.json)。未配置通用接收地址时不创建网络导出器。CI 只使用本机回环接收端。第三方处理器、应用属性、日志和收集器应单独做脱敏验证。

## 3. 验证跨模块链路

- Web 请求通过 `traceparent` 接入。通用包启用 HttpClient 探针，默认监听 SqlSugar、EasyNetQ、Hangfire、通用缓存和轻推。各业务包无需引用 OpenTelemetry SDK。接入时一起更新相应的 ZStack 包。
- [EasyNetQ](../../src/ZStack.Messaging.EasyNetQ/MessageTracing.cs) 的默认发布管道在存在监听器时记录 `EventBus.Publish`，向消息头副本写入 W3C `traceparent`。调用方已有同名头时保留原值。消费端接受字符串或字节形式的头，每次尝试产生一个 `EventBus.Consume`。应用自定义生产管道需要自行传播。
- [Hangfire](../../src/ZStack.Hangfire/JobTracingFilter.cs) 在创建作业时保存 `ZStack.TraceParent`，每次执行记录 `Hangfire.Execute`。自动重试沿用提交时的父级。没有上游的周期任务可开始独立追踪。消息与作业均不复制 Baggage。报表中不使用消息正文、业务参数或任务 ID 分组。
- [通用缓存](Caching.md)同步提供 `ZStack.Caching` 追踪和指标。使用 `zstack.cache.operations` 按结果统计命中、未命中、失败与取消，`zstack.cache.duration` 以秒记录操作耗时。
- [轻推](QingTui.md#追踪轻推调用)的客户端、Redis 凭据存储和 ASP.NET Core 回调分别提供追踪源。按 `zstack.qingtui.operation` 区分查询、凭据签发和消息发送，检查业务失败时的错误类型与平台码。
- SqlSugar 命令跨度为 `SqlSugar.Command`。追踪逻辑库名和操作，避免把原始 SQL、参数或连接串加入标签。检查导出端是否能从同一个 Trace ID 定位请求、发布、消费、作业和数据库调用。

## 4. 灰度与回退

先在隔离接收端验证服务身份、上游采样、指标与跨度数量，再逐实例启用。关注重复导出、处理延迟及指标维度增长。仅停止网络导出时撤去接收地址并重启。完全关闭时移除宿主注册和自行添加的导出器。已有消息和作业可继续执行，缺少追踪头时不会要求重投。需要退回旧版时切换原应用制品和原有报表，保留队列及任务数据。
