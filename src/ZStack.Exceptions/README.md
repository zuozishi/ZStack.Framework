# ZStack.Exceptions

在 .NET 10 / 11 项目中创建应用异常，仅依赖 .NET 运行库。

```csharp
using ZStack.Exceptions;

throw Oops.Business(10001, "订单不存在", statusCode: 404);
```

`Oops.Business(errorCode, publicMessage, statusCode, innerException)` 返回 `AppException`，调用处负责 `throw`。整数业务码独立于状态码。状态默认 400，允许 400 至 599。公开文案必须非空白，调用前请确认适合直接展示给客户端。诊断细节放在 `innerException`。

- `ErrorCode` 保存业务码，`StatusCode` 保存建议的 HTTP 状态。应用可按业务码处理异常。
- 仅 `Business` 创建的 4xx 异常有 `PublicMessage`。请避免直接输出 `Message`、`ErrorMessage`、`InnerException` 或异常对象。
- 保留 `AppException` 旧构造函数和 `Oops.Oh`、`Oops.Bah`、`Oops.Throw`。这些入口的消息仅供内部诊断。400 至 599 的旧错误码同时用作状态码，其余状态为 500。

需要 Web 错误响应时，在宿主中引用 `ZStack.AspNetCore.Exceptions` 并显式调用 `AddZStackExceptions()` 和 `UseExceptionHandler()`。默认 Web 处理器统一将 5xx 映射为 500 和 `internal_error`。
