# ZStack.AspNetCore.Scalar

为 ASP.NET Core 10 或 11 应用提供分组文档界面。安装此包会引入 `ZStack.AspNetCore.OpenApi`。

```csharp
using ZStack.AspNetCore.OpenApi;
using ZStack.AspNetCore.Scalar;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddZStackOpenApi(builder.Configuration.GetSection("OpenApi"));

var app = builder.Build();
app.MapGet("/api/health", () => "ok");
app.MapGet("/api/orders", () => Array.Empty<int>()).WithGroupName("orders");
app.MapZStackOpenApi();
app.MapZStackScalar();
app.Run();
```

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

在开发环境访问 `/scalar`，从文档选择器切换到订单查询。也可直接访问 `/scalar/orders` 单独查看该组。`ScalarPath` 和 `DocumentPath` 分别调整界面与 JSON 路径前缀。部署在子路径时，先在路由前设置 `UsePathBase`。

- 默认仅在 `Development` 开放。若配置 `OpenApi:Environments`，使用该环境列表。配置 `OpenApi:AuthorizationPolicy` 后，JSON、界面、跳转、脚本和图标均要求通过该策略。框架清除这些端点的 `AllowAnonymous` 标记。请由宿主注册认证和授权服务，浏览器加载文档还需要适用的同源登录方式。
- 页面从应用本地加载资源，仅允许同源接口请求，关闭凭据持久化、遥测和 Scalar Agent。请勿在分组标题、描述和示例中填写密钥。
- `OpenApi:EnableScalar=false` 只关闭界面。`OpenApi:Enable=false` 关闭整套文档。修改后重启宿主。
