# ZStack.AspNetCore.UnifyResult

在 .NET 10 和 .NET 11 中按端点启用统一 JSON 响应。运行库只依赖 `ZStack.AspNetCore` 与 ASP.NET Core 共享框架。以下示例为 Minimal API 返回订单列表，分页信息只在当前请求内有效。

```csharp
using ZStack.AspNetCore;
using ZStack.AspNetCore.UnifyResult;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddZStackProblemDetails();
builder.Services.AddZStackUnifyResult();

var app = builder.Build();
app.UseExceptionHandler();
app.UseRouting();
app.MapControllers();
app.MapGet("/orders", (HttpContext http) =>
{
    http.SetUnifyResultExtras(new { page = 1, total = 1 });
    return new[] { new Order(7) };
}).WithZStackUnifyResult();
await app.RunAsync();

public sealed record Order(int Id);
```

```json
{
  "code": 200,
  "success": true,
  "result": [{ "id": 7 }],
  "message": "success",
  "extras": { "page": 1, "total": 1 },
  "traceId": "00-..."
}
```

## 启用范围

- 在控制器类或操作上标记 `[UnifyResult]`，通过 `[NonUnify]` 排除整个控制器或个别操作。排除标记优先。Minimal API 在单条路由上调用 `.WithZStackUnifyResult()`。
- 保留 HTTP 状态码。带数据的 201、202 保留 Location，204 无正文。文件、流、重定向、显式文本、已包装的对象与未标记端点沿用原行为。
- `SetUnifyResultExtras` 接受任意可序列化的公开信息，重复设置时以最后一次为准。只在成功时输出，避免放入凭据、内部状态或原始请求。
- 通过 `AddZStackProblemDetails()` 和 `UseExceptionHandler()` 启用未处理异常的安全 500。需要公开业务错误时可单独安装 `ZStack.AspNetCore.Exceptions` 并登记 `AddZStackExceptions()`。统一响应组件本身不接管异常处理管道。
- 错误的 `success` 为 false，`result` 和 `extras` 均为空。默认使用 HTTP 状态码和通用标题。仅明确标为 `BusinessProblemDetails` 的 4xx 可使用独立的整数业务码与公开提示。不要把异常消息、模型校验值或堆栈放入公开提示。
- 默认保留认证与授权处理器的结果。需要为已标记端点的空 401、403 添加响应体时，在 `UseRouting()` 后、认证和授权前调用 `app.UseZStackUnifyResultStatusCodes()`。它会保留认证挑战头和已有正文。

## 自定义响应

```csharp
builder.Services.AddZStackUnifyResultProvider<ShortProvider>("short", typeof(ShortResult<>));
// 在构建应用后映射
app.MapGet("/short", () => new Order(7)).WithZStackUnifyResult("short");

public sealed record ShortResult<T>(int Code, T? Data, string Message);

public sealed class ShortProvider : IUnifyResultProvider
{
    public object Create(UnifyResultContext context) =>
        new ShortResult<object?>(context.Code, context.Result, context.Message);
}
```

控制器使用 `[UnifyResult("short")]`。提供器通过具名依赖注入按请求解析，名称区分大小写。注册时声明的响应模型用于识别已包装对象和生成 API 描述。使用强类型返回值或 `[ProducesResponseType<T>]`、`.Produces<T>()` 声明实际数据类型，API Explorer 会相应更新模型，无需安装特定的文档组件。
