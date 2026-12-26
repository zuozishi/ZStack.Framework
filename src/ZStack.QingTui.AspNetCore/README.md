# ZStack.QingTui.AspNetCore

为 .NET 10 和 .NET 11 宿主提供[用户对话消息](https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/xiao-xi-tui-song/jie-shou-yong-hu-xiao-xi/)和[智能助理事件](https://www.qingtui.com/devdoc/docs/zhi-neng-zhu-li-kai-fa/)两种独立的入站回调。应用显式映射后才有路由。接收回调不会签发访问令牌或发送回复。

## 接入示例

示例中的应用在入口网关验证来源，仅允许通过网关和 mTLS 认证的服务进入事件端点。应用已注册对应的 ASP.NET Core 认证方案。示例用 `QingTuiGateway` 策略代表已认证网关，实际身份条件由宿主配置。`IOrdersInbox` 为应用实现的持久化业务收件箱，在成功提交后返回。两条路由可分别使用。

```csharp
using ZStack.QingTui.AspNetCore;

builder.Services.AddAuthorization(options =>
    options.AddPolicy("QingTuiGateway", policy =>
        policy.RequireAuthenticatedUser().RequireClaim("source", "trusted-qingtui-gateway")));
builder.Services.AddSingleton<IQingTuiCallbackInbox>(new QingTuiMemoryInbox());
var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

app.MapZStackQingTuiMessages("/hooks/orders/messages", new()
{
    AppId = "orders",
    DomainId = "my-enterprise",
    VerificationToken = builder.Configuration["Hooks:VerificationToken"]
        ?? throw new InvalidOperationException("缺少消息服务器 Token"),
    Codec = app.Services.GetRequiredService<IQingTuiMessageCodec>()
}, (message, services, token) =>
    services.GetRequiredService<IOrdersInbox>().StoreMessageAsync(message, token));

app.MapZStackQingTuiEvents("/hooks/orders/events", new()
{
    AppId = "orders",
    DomainId = "my-enterprise",
    AuthorizationPolicy = "QingTuiGateway"
}, (notification, services, token) =>
    services.GetRequiredService<IOrdersInbox>().StoreEventAsync(notification, token));

app.Run();
```

- 通过机密配置传入消息服务器专用的 `VerificationToken` 和解密密钥。切勿记录明文、签名、完整请求 URL 或原始异常。需同时检查反向代理访问日志和宿主请求日志。公开回调使用 HTTPS。
- `AppId` 为必填，`DomainId` 可选。未指定企业时会接收该应用多个企业的通知。每条路由只使用自身的配置，消息和事件都先验证归属再进入收件箱。
- 处理委托拥有独立的异步作用域。请使用提供的服务容器和取消令牌，避免捕获请求上下文。将耗时业务放到可靠接收之后。HTTP 确认不会包含业务回复或异常详情。
- 默认正文上限 256 KiB，可通过 `MaxRequestBytes` 修改。默认业务处理时限 `ProcessingTimeout` 为 4 秒。用户对话处理时限必须小于 5 秒。超时或业务处理失败返回 503，成功或命中成功记录返回 200。处理器忽略取消时，作用域及占用记录保留到它实际结束。

## 用户对话

验证请求使用 GET，成功后以 UTF-8 文本回显 `echostr` 的明文，拒绝将 JSON 对象或数组作为校验串返回。消息请求使用 POST。两者都先按平台的字典序规则校验 SHA-1 签名，接受十六进制和 Base64 表示，再调用解密器。时间戳按 10 位 Unix 秒或 13 位 Unix 毫秒解析，默认允许偏差 5 分钟，可调整 `TimestampTolerance`。消息支持 `id` 和 `msg_id`，同时存在时要求一致。

官方未指明 AES 模式、填充方式、IV 位置和完整的 POST 外层格式。宿主应按部署规范实现 `IQingTuiMessageCodec` 并注册为单例。`ReadCiphertext` 提取验签使用的原始密文，默认按 UTF-8 读取整个请求体。`Decrypt` 只对通过验签的密文执行解密和封装校验。仅当部署确认使用 Base64 编码的“16 字节 IV 后接 AES-CBC 密文”、PKCS7 填充和 UTF-8 明文时，才可显式注册内置适配器。

```csharp
builder.Services.AddSingleton<IQingTuiMessageCodec>(
    new QingTuiAesCbcMessageCodec(builder.Configuration["Hooks:Base64Key"]
        ?? throw new InvalidOperationException("缺少消息密钥")));
```

## 智能助理

订阅验证和事件 POST 都要求满足具名策略并通过身份认证。官方没有规定统一的请求凭据，请由应用或可信网关验证真实来源，并由认证方案建立身份。禁止仅凭外部可任意填写的请求头信任发送方。端点拒绝 `AllowAnonymous` 元数据。验证请求只接受单一非空 `CHALLENGE` 字段，原样回显 JSON 字节。平台要求 1 秒内完成验证，网关和认证耗时也应计入。普通通知须符合 `event_callback` 格式，支持提及、文字回复、群成员变更。扩展字段从 `Data` 中读取。

## 链路追踪

宿主启用 `ZStack.OpenTelemetry` 后自动订阅 `ZStack.QingTui.AspNetCore`。再调用 `AddZStackAspNetCoreInstrumentation()` 可同时查看入站 HTTP 请求。在 `QingTui.Callback` 上按 `zstack.qingtui.callback` 区分消息和事件，按 `zstack.qingtui.result` 区分验证、已处理、重复、超时或处理失败。进入端点之前被授权中间件拒绝的请求请查看 HTTP 追踪。轻推追踪不记录投递标识、密文、正文或签名。

## 重复投递

若未注入 `IQingTuiCallbackInbox`，每条路由默认使用自己的 `QingTuiMemoryInbox`。相同应用、企业、投递类型和消息或事件 ID 的并发请求等待同一次提交，成功后默认保留 15 分钟。容量默认 10000 条，耗尽时拒绝新增投递，避免提前淘汰去重记录。可将自定义收件箱作为单例注册，替换进程内实现。多实例部署和服务重启需要共享持久化收件箱，并在业务提交端以同一键保证幂等。

回调测试使用本机动态端口、测试身份和人工生成的密文。实际部署的密文格式、凭据、时限和重试行为仍需在已授权环境确认。
