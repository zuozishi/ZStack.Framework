# ZStack.QingTui.Redis

为多个应用实例共享轻推访问令牌、刷新令牌与 JS 票据。依赖 `ZStack.QingTui` 和 StackExchange.Redis。宿主注册并维护 `IConnectionMultiplexer`。

```csharp
using ZStack.QingTui;
using ZStack.QingTui.Redis;

builder.Services.AddZStackQingTui(builder.Configuration.GetRequiredSection("QingTuiClient"));
var key = Convert.FromBase64String(builder.Configuration["QingTuiCache:Key"]
    ?? throw new InvalidOperationException("缺少轻推凭据加密密钥"));
builder.Services.AddZStackQingTuiRedis("orders:prod", key, database: 0);
```

- 为每个环境分配独立前缀和随机生成的 32 字节密钥。通过机密配置源下发相同的 Base64 编码值给同组实例。请勿复用应用 Secret。前缀不允许空白、控制字符或大括号。
- 缓存按平台、应用、机密和凭据类型隔离。值使用 AES-GCM 加密，凭据和锁使用相同 Redis 哈希槽。宿主仍应配置连接加密和最小权限，允许锁、键读写及 Lua 脚本操作。
- 获取锁后再次检查凭据。刷新限时 45 秒，租约 60 秒，写入时原子核对所有者。续期失败保留旧记录，凭据不可读、锁丢失或 Redis 故障时业务调用失败。请勿同时在其他实例使用独立内存缓存签发同一应用的令牌。
- 更换加密密钥时统一切换前缀和密钥，并先停止旧实例办理同一应用的请求。旧记录由 Redis 到期淘汰。

宿主启用 `ZStack.OpenTelemetry` 后自动订阅 `ZStack.QingTui.Redis`。在 `QingTui.Redis.GetOrUpdate` 上查看 `zstack.qingtui.redis.result`，区分命中（`hit`）、写入（`stored`）和失锁（`lock_lost`）。等待过锁时 `zstack.qingtui.redis.waited` 为 true。标签中不含连接信息、键名或凭据值。
