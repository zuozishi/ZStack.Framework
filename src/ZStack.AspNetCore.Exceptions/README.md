# ZStack.AspNetCore.Exceptions

在 ASP.NET Core 10 / 11 宿主中把 4xx 应用异常交给 Problem Details 写入器。

```csharp
using ZStack.AspNetCore.Exceptions;
using ZStack.Exceptions;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddZStackExceptions();

var app = builder.Build();
app.UseExceptionHandler();
app.MapGet("/orders/{id:int}", (int id) =>
{
    if (id != 1)
    {
        throw Oops.Business(10001, "订单不存在", statusCode: 404);
    }

    return Results.Ok(new { id });
});
await app.RunAsync();
```

请求 `/orders/2` 默认返回 HTTP 404 和 `application/problem+json`。

```json
{
  "type": "about:blank",
  "title": "Not Found",
  "status": 404,
  "detail": "订单不存在",
  "code": 10001,
  "traceId": "<trace-id>"
}
```

- 先注册需要优先执行的宿主异常处理器。`AddZStackExceptions()` 自动启用 `AddZStackProblemDetails()` 的 500 兜底与 MVC 模型验证响应。两者可交换顺序和重复调用。
- 只公开 `Oops.Business` 明确指定的 4xx 消息。旧 `Bah`、`Throw` 和直接创建的 `AppException` 在 4xx 时保留状态与数值错误码，省略诊断消息。5xx、非 HTTP 旧错误码和其他异常统一返回 500 与 `internal_error`。
- 保留宿主的 `IProblemDetailsService` 和写入器。没有可接受的格式时保留状态码，正文为空。已开始的响应和已取消的请求不再次写入。
- 宿主控制授权、日志和诊断。处理器不记录异常对象，写入器仍需自行遵守信息公开边界。
