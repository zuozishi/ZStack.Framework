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
- 单独注册业务异常处理器时，应放在 `AddZStackProblemDetails` 之前。该扩展会设置 MVC 校验响应工厂，如需替换可在之后使用 `PostConfigure<ApiBehaviorOptions>`。
- 使用者自行配置认证、授权、日志、诊断和任何自定义 Problem Details 写入器。
