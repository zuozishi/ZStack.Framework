# 从旧版 Oops 和 AppException 迁移

业务项目安装 [ZStack.Exceptions](../../src/ZStack.Exceptions/README.md)，把 `using ZStack.Core.Exceptions;` 改为 `using ZStack.Exceptions;`，重新编译调用方。该包只依赖 .NET 10 / 11 运行库。Web 宿主按需安装 [ZStack.AspNetCore.Exceptions](../../src/ZStack.AspNetCore.Exceptions/README.md)。新项目可用 `dotnet new zstack-webapi --exceptions`。

## 先区分诊断消息和公开文案

旧调用有时将上游错误原文、数据源标识等内部数据拼入异常消息。保留这些调用时，`Message`、`ErrorMessage` 和 `InnerException` 仍可用于内部诊断。仅在确认提示可以直接展示后，改用 `Oops.Business`。

```csharp
using ZStack.Exceptions;

throw Oops.Business(10001, "订单不存在", statusCode: 404);
```

所有工厂都返回 `AppException`，由调用处抛出。业务码取任意 `int`，状态码单独指定。即使业务码恰好是 503，省略状态码时仍使用 400。状态码允许 400 至 599，空白提示会被拒绝。需要保留原因时传入 `innerException`，避免在公开文案中拼接输入值或底层异常。

| 调用 | 异常上的 `ErrorCode` / `StatusCode` | 默认 Web 响应 |
|---|---|---|
| `Oops.Business(10001, "订单不存在", 404)` | 10001 / 404 | HTTP 404，数值 `code` 为 10001，`detail` 为“订单不存在” |
| `Oops.Bah(message)` | 400 / 400 | HTTP 400，数值 `code` 为 400，省略 `detail` |
| `Oops.Throw(HttpStatusCode.Conflict, message)` 或 `new AppException(409, message)` | 409 / 409 | HTTP 409，数值 `code` 为 409，省略 `detail` |
| `Oops.Throw(10001, message)` | 10001 / 500 | HTTP 500，`code` 为 `internal_error`。需要公开业务码时迁移到 `Business` 并选择 4xx |
| `Oops.Oh(message)` 或 `new AppException(message)` | 500 / 500 | HTTP 500，`code` 为 `internal_error` |
| `Oops.Business(10002, message, 503)` | 10002 / 503 | HTTP 500，`code` 为 `internal_error`，隐藏原始业务码和消息 |

旧版整数构造函数和 `Throw` 只将 400 至 599 作为建议状态，其余保留原始错误码并将状态设为 500。无参构造的错误码为 0。仅显式创建的 4xx 业务提示写入 `PublicMessage`。其他情况该属性为 null。

## 启用 Web 处理

```csharp
using ZStack.AspNetCore.Exceptions;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddZStackExceptions();

var app = builder.Build();
app.UseExceptionHandler();
app.MapControllers();
await app.RunAsync();
```

- `AddZStackExceptions()` 同时启用 [基础 Web 包](../../src/ZStack.AspNetCore/README.md)的 Problem Details、MVC 验证响应和通用 500 兜底。可以在它之前或之后调用 `AddZStackProblemDetails()`，多次调用不会重复处理。仅注册基础包时，抛出的业务异常也按未知异常处理。
- 需要优先处理的自定义 `IExceptionHandler` 在 `AddZStackExceptions()` 前注册。适配器只处理最外层的 4xx `AppException`。5xx 与其他异常交给通用 500 兜底。响应已经开始或请求已取消时，适配器不会再次写入。
- 写入器接收 `BusinessProblemDetails`，包含 `type`、`title`、`status`、整数 `code`、`traceId` 和可选 `detail`。基础 Web 的 `validation_failed`、`internal_error` 仍为字符串。客户端应按 HTTP 状态和错误码共同处理。没有可接受的格式时保留状态码，正文为空。
- 处理器通过当前请求的 `IProblemDetailsService.TryWriteAsync` 写入，不把异常对象传入 `ProblemDetailsContext.Exception`。宿主自定义日志、诊断与写入器仍需审查敏感字段。授权挑战、业务端点显式返回的结果和成功正文沿用宿主策略。

[示例订单控制器](../../samples/ApiResultsDemo/OrdersController.cs) 中，`/api/orders/raw/999` 返回 Problem Details，`/api/orders/999` 由可选的统一响应写入器处理，两者都保留 HTTP 404 和业务码 10001。仅使用业务异常功能时无需安装统一响应或 OpenAPI 包。

## 验证

在仓库根目录运行 `dotnet test tests/ZStack.Exceptions.Tests/ZStack.Exceptions.Tests.csproj -c Release`。[单元与 Kestrel 测试](../../tests/ZStack.Exceptions.Tests/)覆盖旧版入口、消息公开规则、控制器与 Minimal API、拒绝输出格式、响应已开始、取消、请求作用域、宿主隔离、处理器顺序和测试日志中的诊断信息。
