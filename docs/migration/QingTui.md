# 轻推迁移指南

新版支持 .NET 10 和 11。原来引用 `ZStack.AspNetCore.QingTui` 的应用将服务注册移到核心包。仅发送消息或查询通讯录的 Worker 不需要 Web 运行时。现有应用需调整调用处。旧版与新版的同名程序集应在不同进程内验证。

| 场景 | 引用与示例 |
|---|---|
| 选取应用、登录、签名、通讯录和出站请求 | [ZStack.QingTui](../../src/ZStack.QingTui/README.md) · [离线示例](../../samples/QingTuiDemo/Program.cs) |
| 在进程间协调令牌和 JS 票据 | [ZStack.QingTui.Redis](../../src/ZStack.QingTui.Redis/README.md) |
| 接收用户消息、智能助理订阅验证和事件 | [ZStack.QingTui.AspNetCore](../../src/ZStack.QingTui.AspNetCore/README.md) |
| 初始化网页 SDK、读取授权码、离线请求、生成菜单链接 | [浏览器示例](../../samples/QingTuiWeb/README.md) |
| 服务端接入消息代理、心跳重连、确认和回复 | [Node.js 智能助理示例](../../samples/QingTuiAssistant/README.md) |

## 旧版接口覆盖范围

以 [9a794de 的旧客户端](https://github.com/zuozishi/ZStack.Framework/tree/9a794de0a9f31322a25d799fd4913b088216b561/framework/ZStack.QingTui) 为基线，按请求路径去重得到 45 条。下表只统计旧路径，新增接口另列。兼容入口保留了历史请求格式，是否能在特定企业中使用取决于部署版本和授权。

| 旧范围 | 路径数 | 新入口与变化 |
|---|---:|---|
| 令牌、票据 | 2 | `GetAccessTokenAsync`、`GetJsApiTicketAsync`。按有效期提前刷新，增加刷新令牌续期 |
| 网页身份、关注者、成员、OpenID | 11 | `GetLoginUserInfoAsync` 和[通讯录方法](QingTui.Directory.md)。历史成员创建、删除的原路径须显式选 `OriginalSdk` |
| 企业和部门 | 7 | `GetDomainIdAsync`、部门读写、分页和增量事件，时间用 `DateTimeOffset` |
| 媒体 | 1 | `UploadMediaAsync`，上传前检查文件名、类型和长度 |
| 文本、图片、文件、图文、通用卡片、文本卡片和键值 | 19 | [消息方法](QingTui.Messages.md)统一要求 `QingTuiRecipient`，另增加 7 种群聊发送 |
| 待办发送和完成 | 3 | 旧协议选 `QingTuiProcessProtocol.V1`，另有 `Bearer`。保留逐人回执 |
| 旧富文本 | 2 | `SendLegacyRichMessageAsync` 仅接受明确名单或全部关注者，需确认目标部署仍支持 |

另提供现行成员接口、多部门和扩展字段、手机号映射、扫码登录、用户对话回调、智能助理事件和单人或群聊的流式文本。临时卡片缺少可确认的独立发送协议，未推测请求路径。

## 1. 从应用入口注册

将旧配置的 `QingTui` 改为 [`QingTuiClient:Clients`](../../schemas/qingtui.schema.json)，应用标识、显示名和密钥分别绑定。可使用 [`--qingtui` 模板选项](../../templates/README.md#选配轻推)。模板默认关闭此项。

```json
{
  "QingTuiClient": {
    "Clients": [
      {
        "AppId": "orders",
        "DisplayName": "订单系统",
        "TrustedWebOrigins": ["https://orders.example.com"]
      }
    ]
  }
}
```

在构建宿主前通过机密配置源提供 `QingTuiClient:Clients:0:Secret`，环境变量名为 `QingTuiClient__Clients__0__Secret`。注册会拒绝缺少凭据、重复 AppId 及无效地址。配置采用启动时的快照，更新后重新构建宿主。请将示例的标识和地址换成自己的值。

```csharp
using ZStack.QingTui;

builder.Services.AddZStackQingTui(builder.Configuration.GetRequiredSection("QingTuiClient"));
```

在业务服务中注入 `IQingTuiClientService`，按已授权的业务配置选取应用。不要允许浏览器任意指定目标 AppId。以下代码只读取成员和映射关系。

```csharp
var client = clients.Get("orders");
var members = await client.GetMembersAsync(1, 20, cancellationToken: ct);
foreach (var member in members)
{
    var openId = await client.GetOpenIdAsync(member.UserId, ct);
    // 将当前 AppId 和 OpenID 一并交给业务服务。
}
```

普通接口缺省使用 `https://open.qingtui.com`，Bearer 待办及流式文本缺省使用 `https://open.qingtui.cn`。私有部署设置全局或应用级 `Host` 后，备用接口跟随该私有地址。需要单独路由时配置应用的 `AlternateHost`。两者均须为受信任的 HTTPS 服务，可含路径前缀。

## 2. 选定唯一的凭据管理方

- 注册和解析客户端不会请求平台。首次使用时签发凭据，后续请求按 `expires_in` 秒数检查是否进入刷新窗口。提前量为有效期的 20%，最多 5 分钟。优先使用[续期接口](https://www.qingtui.com/devdoc/docs/kai-fa-qian-bi-du/kai-shi-kai-fa/)，刷新响应没有替换刷新令牌时沿用其原到期时间。单客户端两次密钥签发至少间隔 2 秒。
- 同一应用并发刷新共享一次操作，单个调用取消仅结束自己的等待。不同应用、密钥、平台及[JS 票据](https://www.qingtui.com/devdoc/docs/ke-hu-duan-api/ji-chu-jie-kou/)分别缓存。获取凭据失败时停止业务请求。外部调用发现访问令牌失效，可用 `RefreshTokenAsync(expiredToken, ct)` 传回被拒绝的旧值。
- 多实例使用[共享存储](../../src/ZStack.QingTui.Redis/README.md)时统一连接、数据库、前缀和加密密钥。同步各实例时钟。让旧版和新版同时对同一应用独立签发会造成凭据相互失效。
- 仅读取操作在明确收到令牌失效码 `42001` 或 `42403` 时最多重试一次。写入、发送、扫码和一次性授权码兑换没有自动重试。捕获 `QingTuiException` 时可记录操作名、`Failure`、`StatusCode` 和 `ErrorCode`。业务码需要结合请求类型判断。禁用 HTTP、代理和追踪中包含原始 URL、头、请求体或回复的记录。

### 选择凭据缓存

| 宿主配置 | 轻推行为 |
|---|---|
| 仅注册 `AddZStackQingTui` | 保留进程内凭据，宿主之间互相隔离 |
| 同时注册 `AddZStackMemoryCache` | 自动使用 `IZStackCache` 保存独立加密的凭据快照。两项注册顺序不限 |
| 同时注册 `AddZStackRedisCache` 和 `AddZStackQingTuiRedis(key)` | 通过 `RedisLeaseCache` 共享凭据，复用缓存的连接、数据库和前缀配置 |
| 沿用 `AddZStackQingTuiRedis(prefix, key, database)` | 使用宿主提供的 `IConnectionMultiplexer`，保留原 Redis 键名和密文格式 |

注册自定义 `IQingTuiCredentialStore` 后，默认内存存储不会覆盖它。自行构造 `QingTuiClient` 时显式传入需要复用的存储。缓存范围只包括应用访问令牌、刷新令牌和 JS 票据，通讯录、消息、扫码会话与回调收件箱仍由各自的业务流程管理。

内存后端为每个宿主生成加密密钥，通用缓存中的 `qt:*` 键仅包含应用范围摘要和凭据种类。请为这些条目保留容量，避免批量清除。轻推使用独立的绝对过期时间，覆盖访问令牌和刷新令牌中较晚的到期时间，最长 365 天。`Cache:LifetimeSeconds` 与 `Cache:SlidingSeconds` 不改变平台凭据的续期时间。

共享方案在宿主安装 `ZStack.QingTui.Redis`，沿用现有 `AddZStackQingTui` 注册。尚未配置 Redis 缓存时按下例注册一次。

```csharp
using ZStack.Caching.Redis;
using ZStack.QingTui.Redis;

builder.Services.AddZStackRedisCache(
    builder.Configuration.GetConnectionString("Cache") ?? throw new InvalidOperationException("缺少 Redis 连接"),
    builder.Configuration.GetRequiredSection("Cache"));
var key = Convert.FromBase64String(builder.Configuration["QingTuiCache:Key"]
    ?? throw new InvalidOperationException("缺少轻推凭据加密密钥"));
builder.Services.AddZStackQingTuiRedis(key);
```

只配置通用 Redis 缓存时，轻推仍在进程内保存凭据。两个模板选择 `--qingtui --cache redis` 后会自动添加共享注册，配置轻推应用时必须通过 `QingTuiCache__Key` 提供 32 字节随机密钥的 Base64 编码。请勿复用应用 Secret。

共享注册使用 `~<Cache:Prefix>:qt:` 独立存放密文和锁。原有独立注册的前缀为 `<keyPrefix>:qt:`。切换时先停止旧签发方，统一新配置和 Redis 键访问权限，确认新实例能取得令牌后再恢复流量。回退前同样要停止新签发方，核对旧凭据是否仍有效。旧数据按自身有效期淘汰。

## 3. 登录和页面接入

[网页登录](https://www.qingtui.com/devdoc/docs/wang-ye-ying-yong-kai-fa/wang-ye-deng-lu/)使用 `GetAuthorizationUri` 构造已登记的回调地址。应用将登录请求绑定到当前会话，收到 `qt_code` 后在服务端单次调用 `GetLoginUserInfoAsync`。校验返回身份所属应用与企业，再建立本地会话。授权码失效时重新发起登录。

网页调用 `GetJsSignatureAsync` 前先移除已消费的授权码。签名使用页面原始地址，保留已有转义和查询顺序，去掉 `#` 及其后的片段，时间为 Unix 毫秒。登记 `TrustedWebOrigins`，由宿主保护签名端点。只返回签名、应用标识、时间戳和随机串。[页面示例](../../samples/QingTuiWeb/README.md)处理 `qt.ready` 和 `qt.error`，使用 `qt.getAuthCode` 或网页回调取得授权码。

[扫码登录](https://www.qingtui.com/devdoc/docs/wang-ye-ying-yong-kai-fa/sao-ma-deng-lu/)需另行开通并分配客户端凭据。`QingTuiQrClient` 使用独立的 `client_id`、密钥和用户会话。宿主管理 HTTP 客户端、会话绑定、有效期及加密保存，刷新成功后整体替换旧会话。

```csharp
var qr = new QingTuiQrClient(http, clientId, secret, ["https://orders.example.com"]);
var entry = qr.GetLoginUri("https://orders.example.com/qr/callback");
// 在回调中核实当前登录会话后兑换一次。
var session = await qr.ExchangeAsync(code, ct);
var profile = await qr.GetUserAsync(session, ct);
// 需要续期时调用 qr.RefreshAsync(session, ct)。
```

## 4. 接入业务

先按[通讯录迁移说明](QingTui.Directory.md)验证末页行为、成员标识字段、部门更新语义和增量游标。按[消息说明](QingTui.Messages.md)选择接收人、卡片、媒体、待办和流式请求。明确调用 `AllFollowers()` 才会广播。按应用、业务单号、收件人保存平台回执，结果未知时先核实，不整批重发。

入站用户消息由宿主提供 `IQingTuiMessageCodec`。只有实际部署已确认密文格式时才选用示例 CBC 适配器。智能助理事件由宿主的具名策略核验来源。默认去重在单进程内生效，多副本或要求重启后去重的应用应实现持久化 `IQingTuiCallbackInbox`，先提交收件记录再确认。参见[回调配置](../../src/ZStack.QingTui.AspNetCore/README.md)。

### 追踪轻推调用

已启用 [ZStack.OpenTelemetry](OpenTelemetry.md) 的宿主升级相关包后会自动订阅三个轻推追踪源，无需再填 `OpenTelemetry:Traces`。首次接入时在宿主注册一次。Web 宿主要同时查看入站 HTTP 请求，可在返回的构建器上调用 `AddZStackAspNetCoreInstrumentation()`。

```csharp
using ZStack.OpenTelemetry;
using ZStack.QingTui;

builder.Services.AddZStackOpenTelemetry(builder.Configuration);
builder.Services.AddZStackQingTui(builder.Configuration.GetRequiredSection("QingTuiClient"));
```

按 Trace ID 查看一次调用。以收到消息后发送回复为例，先找到 `QingTui.Callback`，再查找 `zstack.qingtui.operation=message.send` 的 `QingTui.Request`。首次发送时还会看到 `QingTui.Credential` 和 `token.issue` 请求。多个调用等待同一次续期时，只在发起续期的链路上记录一次凭据操作。

| 排查目标 | 查看字段 |
|---|---|
| 读取时令牌过期 | `zstack.qingtui.retry_code` 和 `zstack.qingtui.retry_count` 记录触发重试的业务码与次数。只读查询按接口约定最多重试一次 |
| 凭据耗时 | `zstack.qingtui.credential` 区分 `access` 与 `ticket`，`zstack.qingtui.cache` 区分 `hit`、`miss` 和 `refresh`。使用共享存储时再看 `QingTui.Redis.GetOrUpdate` 的等待和失锁情况 |
| HTTP 成功但业务失败 | 查看 `error.type` 和平台返回的 `zstack.qingtui.error_code`。待办按 `zstack.qingtui.process.failed` 和 `zstack.qingtui.process.unknown` 汇总，具体收件人查业务回执 |
| 重复回调 | 在 `QingTui.Callback` 上查看 `zstack.qingtui.result`。首次处理为 `processed`，命中成功记录为 `duplicate` |

轻推包只使用 `ActivitySource`，沿用宿主采样与导出设置。默认没有网络导出。轻推标签不含应用或成员标识、查询串、密钥、凭据、正文及异常原文。自定义 HTTP 处理器、网关与应用日志需要另行检查。

## 5. 验证和回退

1. [本机验证](../../README.md#轻推示例与联调)覆盖模拟请求、动态端口上的 HTTPS 分块传输、Web 回调和可选的专用 Redis 实例。网页和代理示例用模拟 SDK 运行。测试不接触企业数据。
2. 在获准的测试租户中先只读核对主机、应用权限、配额、身份映射和末页，再核对回调封装、代理缓冲及客户端 SDK 兼容性。只留脱敏记录。
3. 切换前停止旧写入方和旧凭据刷新方，保存同步游标、待办回执与未决请求。经授权后先验证指定测试收件人，再逐步扩大范围。通讯录变更和发送各自单独核对。
4. 回退时先暂停新写入、定时任务和刷新，核对已处理事件和未决回执，再恢复旧入口和最后确认的游标。应用回退无法撤销已经送达的消息或自动恢复目录数据。
