# ZStack.Caching.Redis

使用 StackExchange.Redis 跨宿主共享 `IZStackCache` 的 JSON 快照。安装本包会引入 `ZStack.Caching`。

```csharp
using ZStack.Caching;
using ZStack.Caching.Redis;

builder.Services.AddZStackRedisCache(builder.Configuration.GetConnectionString("Cache")
    ?? throw new InvalidOperationException("请配置 ConnectionStrings__Cache。"),
    builder.Configuration.GetSection("Cache"));
```

```json
{
  "Cache": {
    "Prefix": "orders-dev-v1",
    "LifetimeSeconds": 300,
    "SlidingSeconds": 60
  }
}
```

- 使用机密配置提供 `ConnectionStrings__Cache`，例如本机专用实例的 `127.0.0.1:6379,defaultDatabase=0`。首次访问时创建专用连接，由宿主容器释放。省略连接串参数时复用宿主注册的 `IConnectionMultiplexer`。
- `Prefix` 必填，允许 1 到 128 个 ASCII 字母、数字、点、短横线或下划线。请按应用、环境和契约版本隔离。同一前缀内使用一致的序列化设置。
- 单键 Lua 脚本原子写入值和有效期、读取并续期。Redis 需允许脚本以及 `TIME`、`HSET`、`HMGET`、`PEXPIRE`、`PTTL`、`DEL`。使用 Redis 服务端时钟计算上限。
- 连接、脚本、序列化异常直接返回给调用方。已发出的命令无法通过取消令牌撤回。回源只在同一宿主内合并。不要将普通缓存当作分布式锁、租约或凭据库。
