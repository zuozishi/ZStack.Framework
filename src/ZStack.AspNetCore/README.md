# ZStack.AspNetCore

为 ASP.NET Core 提供可选的错误响应约定。该包不会自动注册控制器、映射端点或改写成功结果。

```csharp
using ZStack.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddZStackProblemDetails();

var app = builder.Build();
app.UseExceptionHandler();
app.UseRouting();
app.MapControllers();
await app.RunAsync();
```

- `[ApiController]` 模型验证失败返回 HTTP 400，错误代码为 `validation_failed`。Minimal API 的参数绑定沿用宿主行为。
- 未处理异常返回 HTTP 500，错误代码为 `internal_error`。客户端不接受可用格式时保留 500 和空正文。已开始的响应和取消的请求不会再次写入。
- 默认 Problem Details 包含 `type`、`title`、`status`、`code` 和 `traceId`。不包含异常消息、堆栈、请求值或完整 ModelState。
- 可用 `AddZStackExceptionHandler<THandler>()` 注册单例 `IExceptionHandler`。它包含 `AddZStackProblemDetails()`，保持 500 兜底最后执行。同一处理器只注册一次。使用原生 `AddExceptionHandler<THandler>()` 时应先于通用兜底注册。
- MVC 校验响应工厂可在注册之后用 `PostConfigure<ApiBehaviorOptions>` 替换。
- 使用者自行配置认证、授权、日志、诊断和任何自定义 Problem Details 写入器。

## 可选适配器

- `ZStack.AspNetCore.Exceptions` 的 `AddZStackExceptions()` 将明确公开的 4xx 业务提示写入 `BusinessProblemDetails.Detail`，业务码位于 `code`。只有经筛选的消息才能写入此字段。错误输出由当前请求作用域的 `IProblemDetailsService` 处理。
- `ZStack.AspNetCore.UnifyResult` 的 `AddZStackUnifyResult()` 为已标记的端点提供统一 JSON 模型。未标记的端点继续使用上述默认行为。

## 请求辅助方法

在路由匹配后使用 `context.GetMetadata<T>()` 读取当前端点优先级最高的一项元数据，缺失时返回 null。先启用 `app.UseWebSockets()`，再用 `context.IsWebSocketRequest()` 检查实际握手。旧版把路径 /ws 当成握手的行为已移除。路径限制、认证和授权仍需由应用配置。
