# ZStack.QingTui.Redis

为多个应用实例共享轻推访问令牌、刷新令牌与 JS 票据。安装本包会引入 `ZStack.QingTui` 和 `ZStack.Caching.Redis`。

## 复用 Redis 缓存

宿主已有 `AddZStackRedisCache` 时保留原注册。用 `QingTuiCache__Key` 提供独立的 32 字节随机密钥的 Base64 编码，所有实例使用同一个密钥。

```csharp
using ZStack.Caching.Redis;
using ZStack.QingTui;
using ZStack.QingTui.Redis;

builder.Services.AddZStackRedisCache(
    builder.Configuration.GetConnectionString("Cache") ?? throw new InvalidOperationException("缺少 Redis 连接"),
    builder.Configuration.GetRequiredSection("Cache"));
builder.Services.AddZStackQingTui(builder.Configuration.GetRequiredSection("QingTuiClient"));
var key = Convert.FromBase64String(builder.Configuration["QingTuiCache:Key"]
    ?? throw new InvalidOperationException("缺少轻推凭据加密密钥"));
builder.Services.AddZStackQingTuiRedis(key);
```

轻推使用缓存后端的连接和默认数据库。也支持不传连接串、由宿主管理 `IConnectionMultiplexer` 的缓存注册方式。`Cache:Prefix` 必填，例如 `orders-prod`。普通缓存使用 `orders-prod:`，共享凭据及锁使用 `~orders-prod:qt:`。普通缓存的搜索和删除无法访问这组记录。凭据寿命由平台返回值与刷新令牌到期时间决定。显式启用共享后，缺少后端或连接故障会阻止使用凭据。

## 沿用独立连接

已使用独立前缀和宿主 `IConnectionMultiplexer` 的应用可继续使用原重载，保留原数据库、键名和密文格式。

```csharp
builder.Services.AddZStackQingTuiRedis("orders:prod", key, database: 0);
```

同一应用只能选择一种凭据存储。从独立前缀切到缓存配置时，先停止全部旧签发方，再统一启用新配置。新前缀首次访问会重新签发，旧记录会自然过期。

## 运行约定

- 为每个环境分配独立前缀和随机生成的 32 字节密钥。通过机密配置源下发相同的 Base64 编码值给同组实例。请勿复用应用 Secret。前缀不允许空白、控制字符或大括号。
- 缓存按平台、应用、机密和凭据类型隔离。值使用 AES-GCM 加密，凭据和锁使用相同 Redis 哈希槽。宿主仍应配置连接加密和最小权限，允许锁、键读写及 Lua 脚本操作。
- 获取锁后再次检查凭据。刷新限时 45 秒，租约 60 秒，写入时原子核对所有者。续期失败保留旧记录，凭据不可读、锁丢失或 Redis 故障时业务调用失败。请勿同时在其他实例使用独立内存缓存签发同一应用的令牌。
- 更换加密密钥时统一切换前缀和密钥，并先停止旧实例办理同一应用的请求。旧记录由 Redis 到期淘汰。

宿主启用 `ZStack.OpenTelemetry` 后自动订阅 `ZStack.QingTui.Redis`。在 `QingTui.Redis.GetOrUpdate` 上查看 `zstack.qingtui.redis.result`，区分命中（`hit`）、写入（`stored`）和失锁（`lock_lost`）。等待过锁时 `zstack.qingtui.redis.waited` 为 true。标签中不含连接信息、键名或凭据值。
