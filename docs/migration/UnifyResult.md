# 从旧版 UnifyResult 迁移

在 Web 项目安装 [ZStack.AspNetCore.UnifyResult](../../src/ZStack.AspNetCore.UnifyResult/README.md)。新应用可运行 `dotnet new zstack-webapi --unify-result`，需要同时处理业务异常时追加 `--exceptions`。两个功能可独立使用。

## 1. 先选端点，再切换客户端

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
app.MapGet("/inventory/{id:int}", (int id) => new Stock(id, 12))
   .WithZStackUnifyResult();
app.Run();

public sealed record Stock(int Id, int Available);
```

`AddZStackUnifyResult()` 允许重复调用。原有控制器和 Minimal API 默认保持其响应格式。未处理异常由应用选择的异常管道负责。需要公开业务错误时，安装 [Web 异常适配包](../../src/ZStack.AspNetCore.Exceptions/README.md)并将上例的 `AddZStackProblemDetails()` 换成 `AddZStackExceptions()`。保留 `UseExceptionHandler()`。

| 旧入口 | 迁移方式 |
|---|---|
| `UnifyResultComponent` 和全局开关 | 显式注册服务。仅对需要统一格式的控制器类、操作标注 `[UnifyResult]`，Minimal API 单条路由调用 `.WithZStackUnifyResult()` |
| `[NonUnify]` | 保留。类或操作任一处排除即生效。Minimal API 可移除启用调用或使用 `.WithMetadata(new NonUnifyAttribute())` |
| `UnifyContext.Fill/Take` | 在当前请求调用 `HttpContext.SetUnifyResultExtras(new { page, pageSize, total })`。任意可序列化对象都可用，最后一次设置生效，在提供器中通过 `context.Extras` 读取 |
| `[UnifyProvider]`、`[UnifyModel]` 和全局提供器表 | 在当前宿主注册具名提供器并选择模型，见下文 |
| `[UnifyResult(typeof(Order), 201)]` | 启用统一响应后，用 `[ProducesResponseType<Order>(201)]` 声明业务数据类型与状态。Minimal API 可用 `.Produces<Order>(201)` |
| `UseUnifyResultStatusCodes()` | 默认保留原生挑战和拒绝结果。确需填充空正文的 401、403 时，在 `UseRouting()` 之后、认证授权之前添加 `app.UseZStackUnifyResultStatusCodes()` |

## 2. 核对 HTTP 状态和正文

默认响应使用 `RESTfulResult<T>`。外层六个字段固定为 `code`、`success`、`result`、`message`、`extras` 和 `traceId`。成功时 `message` 为 `success`，`result` 为原数据。失败时 `success` 为 false，`result` 和 `extras` 均为 null。客户端先判断 HTTP 状态和是否有正文，再读取业务码。

| 已标记端点 | HTTP | 正文或响应头 |
|---|---|---|
| 普通 JSON 对象、`Ok(order)` | 200 | `code` 为 200，数据在 `result` |
| 带对象的 `Created`、`Accepted` | 201、202 | `code` 与 HTTP 一致，保留 Location |
| `NoContent()` | 204 | 空正文 |
| `BadRequest(object)`、MVC 自动验证失败、Minimal API 的 `TypedResults.ValidationProblem` | 400 | `code` 为 400，通用提示。不会把原错误对象、输入或 ModelState 带入响应 |
| [业务异常](Exceptions.md) `Oops.Business(10001, "订单不存在", 404)` | 404 | `code` 为 10001，`message` 为“订单不存在” |
| 未处理异常 | 500 | `code` 为 500，通用提示和追踪标识。错误写入器在客户端拒绝 JSON 时只保留 HTTP 状态 |

使用 `IProblemDetailsService` 时，统一写入器仅识别框架的模型验证失败、通用 500 和明确公开的业务问题。只有 `BusinessProblemDetails` 的 4xx 提示可作为业务消息输出。不要将原始异常、查询值、令牌、详细校验信息或诊断对象放入公开字段。主动返回的 4xx/5xx 对象会被筛掉，依赖原有错误字段的调用方应先保留未标记端点。

文件、流、重定向、文本结果、无正文结果和已经包装的模型沿用原生输出。响应已开始或请求已取消时不会再次写入。没有匹配路由的 404 和 Minimal API 在调用处理器前发生的参数绑定失败继续由宿主处理。可选认证适配器只为已选择统一响应的端点补充空 401、403，保留挑战头及已有正文。

## 3. 自定义提供器与文档

```csharp
builder.Services.AddZStackUnifyResultProvider<ShortProvider>("short", typeof(ShortResult<>));

public sealed record ShortResult<T>(int Code, T? Data, string Message);

public sealed class ShortProvider : IUnifyResultProvider
{
    public object Create(UnifyResultContext context) =>
        new ShortResult<object?>(context.Code, context.Result, context.Message);
}
```

用 `[UnifyResult("short")]` 或 `.WithZStackUnifyResult("short")` 选择提供器。操作上的名称优先于控制器。具名提供器通过依赖注入按请求创建，可注入作用域服务。名称区分大小写，重复声明相同配置不会重复注册，同名冲突会在注册时失败。

提供器负责构造正文。原 HTTP 状态在 `context.StatusCode` 中，业务码在 `context.Code` 中。请让返回类型匹配注册的模型。API Explorer 使用该模型更新有明确类型的响应描述。对于无具体类型的 `IActionResult` 或 `IResult`，用上表中的原生响应声明注明业务数据类型和状态。控制器错误可以声明 `[ProducesResponseType<ProblemDetails>(404, "application/problem+json")]`，Minimal API 用 `.ProducesProblem(404)`。标记端点的文档将对应显示统一模型和 `application/json`。

## 4. 验证与回退

在仓库根目录执行 `dotnet test tests/ZStack.AspNetCore.UnifyResult.Tests -c Release`。测试在本机动态端口验证 MVC、Minimal API、OpenAPI、并发请求和多个宿主。

启动[示例](../../samples/ApiResultsDemo/Program.cs)后，对照以下请求验证客户端迁移。

```sh
dotnet run --project samples/ApiResultsDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080
```

1. `GET /api/orders?page=1&pageSize=2` 核对订单数组和分页字段。再请求 `GET /api/orders/1`，确认上次请求的页码没有保留。
2. 对比 `GET /api/orders/999` 和 `GET /api/orders/raw/999`。两者均为 HTTP 404，前者返回统一格式，后者返回 Problem Details。
3. 查看 `GET /openapi/default.json`，核对声明的成功和错误模型。旧客户端依赖 HTTP 200 或原错误结构时，保留旧路由并通过版本化端点逐步迁移。

回退单个端点时，移除启用调用或给控制器操作加 `[NonUnify]`。整体验证通过后，可移除其余启用标记和统一响应服务。独立的异常处理管道仍可保留。
