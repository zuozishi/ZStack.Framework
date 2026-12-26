# ZStack.AspNetCore.OpenApi

在 ASP.NET Core 10 或 11 中使用内置 OpenAPI 生成器，按分组提供 JSON 文档。此包可单独安装，界面由可选包 `ZStack.AspNetCore.Scalar` 提供。

```csharp
using ZStack.AspNetCore.OpenApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddZStackOpenApi(builder.Configuration.GetSection("OpenApi"));

var app = builder.Build();
app.MapGet("/api/health", () => "ok");
app.MapGet("/api/orders", () => Array.Empty<int>()).WithGroupName("orders");
app.MapZStackOpenApi();
app.Run();
```

`appsettings.json` 中的分组名用于 URL，值用于文档标题。

```json
{
  "OpenApi": {
    "Groups": {
      "default": "服务状态",
      "orders": "订单查询"
    }
  }
}
```

- 开发环境下，访问 `/openapi/default.json` 查看健康检查，访问 `/openapi/orders.json` 查看订单。控制器用 `[ApiExplorerSettings(GroupName = "orders")]` 分组。
- 无需配置时可直接调用 `AddZStackOpenApi()`。未分组的接口仅进入 `default`，缺少该组时自动补入，标题为“默认”。未登记的其他组不生成文档。
- 默认仅在 `Development` 映射。设置 `Environments` 字符串数组可替换允许环境列表。开放到其他环境前，建议先注册身份认证和访问策略，再将 `AuthorizationPolicy` 设为该策略名。文档与业务接口分别授权。
- `DocumentPath` 可改为本地路径前缀，如 `/docs/specs`。`Enable: false` 关闭文档与可选界面。配置在注册时读取，修改后重启宿主。
