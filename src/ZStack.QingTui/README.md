# ZStack.QingTui

适用于 .NET 10 和 11 的轻推开放平台服务端客户端。提供多应用凭据管理、网页与扫码登录、JS 签名、通讯录、关注者、媒体、消息、待办和流式文本。无需 ASP.NET Core 或 Redis。

## 注册应用

```csharp
using ZStack.QingTui;

builder.Services.AddZStackQingTui(builder.Configuration.GetRequiredSection("QingTuiClient"));
```

```json
{
  "QingTuiClient": {
    "Clients": [
      {
        "AppId": "orders",
        "DisplayName": "订单通知",
        "TrustedWebOrigins": ["https://orders.example.com"]
      }
    ]
  }
}
```

通过机密配置源注入 `QingTuiClient:Clients:0:Secret`。注册时校验配置，首次调用时获取凭据。`TrustedWebOrigins` 只填写 HTTPS 来源，留空会禁用网页签名和生成登录跳转地址。私有部署可覆盖 `Host` 和 `AlternateHost`，后者供 Bearer 待办及流式文本使用。

```csharp
var app = serviceProvider.GetRequiredService<IQingTuiClientService>().Get("orders");
var members = await app.GetMembersAsync(1, 10);
var signature = await app.GetJsSignatureAsync("https://orders.example.com/order?id=1#detail");
```

发送前先用 `GetOpenIdAsync` 映射成员，再显式选择 `QingTuiRecipient`。写入、发送和一次性授权码操作不会自动重试。遇到 `QingTuiException` 时记录错误分类和业务码，先核对有副作用的请求是否已执行。

## 凭据缓存

单进程可直接使用默认的本地凭据存储。宿主已注册 `ZStack.Caching` 的内存后端时，轻推自动使用同一个 `IZStackCache`，注册顺序不限。

```csharp
using ZStack.Caching;
using ZStack.QingTui;

builder.Services.AddZStackMemoryCache();
builder.Services.AddZStackQingTui(builder.Configuration.GetRequiredSection("QingTuiClient"));
```

内存缓存中的 `qt:*` 键保留给轻推，应用范围由平台、应用标识与密钥的摘要区分。每个宿主使用独立的随机密钥加密凭据。访问令牌与 JS 票据独立刷新，存储寿命覆盖仍然有效的刷新令牌，忽略通用缓存的默认寿命和滑动期限。请勿批量删除仍在使用的凭据。

多实例部署时安装 `ZStack.QingTui.Redis`，在 `AddZStackRedisCache` 之外显式调用 `AddZStackQingTuiRedis(key)`。单独注册通用 Redis 缓存不会启用共享凭据。自行注册的 `IQingTuiCredentialStore` 优先于默认存储。直接创建客户端时可传入宿主解析的凭据存储。

## 链路追踪

宿主启用 `ZStack.OpenTelemetry` 后会自动订阅 `ZStack.QingTui`。轻推只使用 .NET 的 `ActivitySource`，无需在客户端配置采样或导出。

- 按 `zstack.qingtui.operation` 查找 `QingTui.Request`。同一次查询的凭据获取、HTTP 请求和过期重试在同一条链路上。HTTP 200 仍可能有平台错误或无效响应，请核对 `error.type` 和 `zstack.qingtui.error_code`。
- `QingTui.Credential` 记录凭据类型与缓存结果。`QingTui.Sign` 用于网页签名，`QingTui.Stream` 关联占位与流式发送。
- 轻推标签不记录应用或成员标识、令牌、签名、URL、消息正文和异常原文。

## 部署

- 相同凭据的并发刷新共享结果。某个调用方取消等待不影响其他调用方。
- 轻推网页授权由服务端交换 `qt_code`，扫码登录使用独立的 `QingTuiQrClient`。仅将签名参数返回前端，令牌、票据和应用密钥留在服务端。
- 默认 HTTP 传输禁用重定向与 Cookie。自备 `HttpClient` 由宿主管理，请关闭自动重定向和写入重试，避免在 HTTP 日志、代理和追踪中记录查询串、请求体或授权头。
- 接收消息与智能助理事件可另装 `ZStack.QingTui.AspNetCore`，由宿主选择路径、授权方式及解密实现。

[轻推开发文档](https://www.qingtui.com/devdoc/)
