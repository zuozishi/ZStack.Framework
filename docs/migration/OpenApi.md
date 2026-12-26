# 从旧版 OpenApiComponent 迁移

[旧组件](https://github.com/zuozishi/ZStack.Framework/blob/9a794de0a9f31322a25d799fd4913b088216b561/framework/ZStack.AspNetCore/Components/OpenApiComponent.cs)随 Web 包自动加载，默认向所有环境开放文档和界面。新版按需安装、注册和映射。默认只在 `Development` 提供已映射的文档。

## 1. 按需选择包和入口

| 需要的能力 | 安装包 | 构建后调用 | 新建 Web 项目 |
|---|---|---|---|
| 仅提供 JSON | [ZStack.AspNetCore.OpenApi](../../src/ZStack.AspNetCore.OpenApi/README.md) | `app.MapZStackOpenApi()` | `dotnet new zstack-webapi --openapi` |
| JSON 和交互界面 | [ZStack.AspNetCore.Scalar](../../src/ZStack.AspNetCore.Scalar/README.md)，会引入文档包 | 再调用 `app.MapZStackScalar()` | `dotnet new zstack-webapi --scalar` |

两种方式都在构建前调用一次 `AddZStackOpenApi`。仅提供 JSON 时省去下例中的 Scalar 命名空间与映射。同一宿主的每类文档端点只映射一次。Scalar 需要同时映射本地 JSON，两个映射方法的调用顺序不限。

```csharp
using ZStack.AspNetCore.OpenApi;
using ZStack.AspNetCore.Scalar;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddZStackOpenApi(builder.Configuration.GetSection("OpenApi"));

var app = builder.Build();
app.MapControllers();
app.MapGet("/api/health", () => "ok");
app.MapGet("/api/orders/{id:int}", (int id) => new { id }).WithGroupName("orders");
app.MapZStackOpenApi();
app.MapZStackScalar();
app.Run();
```

## 2. 核对配置与旧链接

保留原 `OpenApi` 节名。将旧 `Configuration/app.json` 中的配置放入 `appsettings.json`，或按目录配置约定放入 `Configuration/defaults/app.json`。用[新版 Schema](../../schemas/openapi.schema.json)检查配置，Schema 本身放在配置目录外。服务注册时读取本次配置，修改后重启应用。

```json
{
  "OpenApi": {
    "Enable": true,
    "EnableScalar": true,
    "Groups": {
      "default": "服务状态",
      "orders": "订单查询"
    }
  }
}
```

| 配置或入口 | 迁移后的行为 |
|---|---|
| `Enable`、`EnableScalar` | 保留原开关。显式映射后均默认为 `true`。前者关闭全部文档，后者只关闭界面 |
| `Groups` | 键为分组名，值为标题。缺少 `default` 时补入，标题为“默认”。未分组的接口只进该组，其他未登记分组不生成文档 |
| `/openapi/{documentName}.json` | 保留默认地址。可将 `DocumentPath` 改为 `/docs/specs` 等本地路径前缀 |
| `/scalar` | 跳转到 `/scalar/`，在选择器中默认显示 `default`。旧链接 `/scalar/default` 仍可单独查看默认组，其他组也可直接访问，例如 `/scalar/orders`。可通过 `ScalarPath` 改前缀 |

控制器保留 `[ApiExplorerSettings(GroupName = "orders")]`，最小 API 使用 `WithGroupName("orders")`。分组名以英文字母或数字开头，只允许英文字母、数字、点、下划线和短横线。匹配时忽略大小写。迁移前核对旧应用中仅大小写不同的分组，避免混合原本独立的接口。分组决定文档内容，业务接口的权限仍由应用分别控制。

两个路径前缀必须不同，可以互相嵌套，如 `/docs` 和 `/docs/specs`。前缀用斜线开头、末尾不加斜线，路径段只允许英文字母、数字、下划线和短横线。映射界面时，保留 `scalar.js`、`scalar.aspnetcore.js` 和 `favicon.svg` 给本地资源使用。未知分组的文档及界面链接在通过授权后返回 404。

统一响应包含数组时，请检查客户端使用的模型引用。例如 .NET 10 默认可能生成 `RESTfulResultOfOrder[]`。根据 [OpenAPI 组件命名规则](https://spec.openapis.org/oas/v3.1.1.html#components-object)，本包通过 [CreateSchemaReferenceId](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/openapi/customize-openapi?view=aspnetcore-10.0) 将名称中的 `[]` 替换为 `-Array`。订单列表的引用因此变为 `RESTfulResultOfOrder-Array`，JSON 正文和数组类型保持不变。

## 3. 设置访问范围

`Environments` 替换默认允许列表。仅添加 `AuthorizationPolicy` 时仍然只在开发环境映射。若允许生产环境且未指定策略，访问权限取决于宿主的授权设置，可能公开文档。建议先配置认证与具名策略，再扩大允许环境。

以下示例假设应用已有浏览器可用的登录方案。在构建前注册策略，并在映射前接入认证和授权中间件。

```csharp
builder.Services.AddAuthorization(options =>
    options.AddPolicy("Docs.Read", policy => policy.RequireAuthenticatedUser().RequireRole("DocsReader")));

// 构建 app 后
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
```

```json
{
  "OpenApi": {
    "Environments": ["Development", "Staging"],
    "AuthorizationPolicy": "Docs.Read"
  }
}
```

同一策略覆盖 JSON、页面、入口跳转、脚本和图标。框架清除这些端点的 `AllowAnonymous` 标记，保留宿主的授权要求，包括路由组的 `RequireAuthorization()` 和回退策略。登录流程由宿主负责。Scalar 使用包内资源，浏览器请求限制在同源，关闭遥测、Agent 和认证信息持久化。文档不会替浏览器把访问令牌填到试调请求中。请勿在文档说明、标题和示例里写入凭据。

### 不再沿用的旧行为

新版没有移植组件扫描、`App.GetOptions` 静态读取、自动插入 `UseEndpoints` 和所有环境默认公开文档的行为。请移除原有 `OpenApiComponent` 注册。依赖 `/scalar` 精确跳转到 `/scalar/default` 的探测脚本应改为跟随跳转，或直接检测默认文档的 JSON。

## 4. 验证与回退

从仓库根目录启动[独立示例](../../samples/OpenApiDemo/Program.cs)。

```sh
dotnet run --project samples/OpenApiDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080
```

1. 查看[服务状态](http://127.0.0.1:5080/openapi/default.json)和[订单查询](http://127.0.0.1:5080/openapi/orders.json)，对比标题、接口清单和客户端依赖的模型。进入 [Scalar](http://127.0.0.1:5080/scalar/) 切换文档，试调 `GET /api/orders/1`。
2. 子路径部署时在 `UseRouting()` 前设置 `UsePathBase("/gateway")`。启动示例时可追加 `--PathBase /gateway`，从 `/gateway/scalar` 进入，确认脚本和 JSON 地址均保留该前缀。
3. 按默认配置切换至 `Production`，核对文档路径返回 404。对设置了策略的环境，分别用匿名用户、普通用户和具备角色的用户访问 JSON、入口和资源，核对认证方案对应的挑战、拒绝和成功响应。
4. 需要快速关闭时设置 `OpenApi__Enable=false` 并重启。只撤下界面可设 `OpenApi__EnableScalar=false`。回退到旧制品前重新核对访问边界，旧组件不会应用上述环境列表和策略。
