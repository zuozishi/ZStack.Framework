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
- 存储键名直接拼接配置前缀、冒号和业务键，如 `orders-dev-v1:product:42`。业务键以明文保存。请独占此前缀，升级后旧哈希键按原 TTL 过期，应用从空缓存开始。
- `await cache.SearchKeysAsync("product:*", limit: 50, cancellationToken: ct)` 返回当前前缀下的原始业务键，例如 `product:42`。`*` 匹配任意长度，`?` 匹配单个 Unicode 标量。默认上限 100，搜索不续期。
- 无通配符的搜索需允许 `EXISTS`。模糊搜索通过 `SCAN MATCH` 分批扫描，集群按主节点分别遍历游标。每次调用独立去重，结果顺序不固定，并发修改时可能发生变化。达到上限就停止，匹配稀疏时仍可能扫描整个数据库。按需传入超时令牌。
- 单键 Lua 脚本原子写入值和有效期、读取并续期。Redis 需允许脚本以及 `TIME`、`HSET`、`HMGET`、`PEXPIRE`、`PTTL`、`DEL`。使用 Redis 服务端时钟计算上限。
- 连接、脚本、序列化异常直接返回给调用方。已发出的命令无法通过取消令牌撤回。回源只在同一宿主内合并。不要将普通缓存当作分布式锁、租约或凭据库。

## 带租约的二进制缓存

两种注册方式同时提供 `RedisLeaseCache`，使用相同连接和数据库，独占 `~<Prefix>:`。普通 `IZStackCache` 的键搜索、写入和删除只作用于 `<Prefix>:`。租约缓存按原样保存字节，内容保护由调用方负责。轻推通过 `ZStack.QingTui.Redis` 的 `AddZStackQingTuiRedis(key)` 接入。

先调用 `GetAsync` 读取。需刷新时用 `TryAcquireAsync` 获取租约，使用 `await using` 释放。获取后再次读取，在租约有效期内用 `TryPublishAsync` 提交新值与有效期。失锁返回 false，原值和其他持有者的锁保持不变。业务键应包含 Redis 哈希标签（如 `orders:{42}`），后缀 `:lock` 保留给锁。需允许 `GET`、`SET`、`DEL` 和 Lua 脚本操作。
