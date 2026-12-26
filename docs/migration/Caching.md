# 从 CacheComponent 迁移到通用缓存

旧版 `CacheComponent` 将 NewLife 缓存写入进程级 `Cache.Default`。新应用在启动入口为每个宿主选择一种后端，业务类构造函数接收 `IZStackCache`。仅引用包不会启动连接或注册服务。

## 选择后端

内存方案安装 `ZStack.Caching`。不需要配置时直接调用 `builder.Services.AddZStackMemoryCache()`。

```csharp
using ZStack.Caching;

builder.Services.AddZStackMemoryCache(builder.Configuration.GetSection("Cache"));
```

共享方案安装 `ZStack.Caching.Redis`，在启动入口改用以下注册。应用已经管理 `IConnectionMultiplexer` 时，可省略连接串参数，复用其默认数据库。两种方式均不替换现有的默认连接。

```csharp
using ZStack.Caching;
using ZStack.Caching.Redis;

builder.Services.AddZStackRedisCache(builder.Configuration.GetConnectionString("Cache")
    ?? throw new InvalidOperationException("请提供缓存连接。"),
    builder.Configuration.GetSection("Cache"));
```

```json
{
  "Cache": {
    "CacheType": "Redis",
    "Prefix": "orders-prod-v2",
    "LifetimeSeconds": 300,
    "SlidingSeconds": 60
  }
}
```

| 旧配置或用法 | 新约定 |
|---|---|
| `Cache:CacheType` | 可选，若填写必须与显式注册的 Memory 或 Redis 一致。[独立示例](../../samples/CacheDemo/Program.cs)演示由应用读取并选择后端 |
| `Cache:Redis:Server`、`Db`、`Password`、`Timeout` 或 `ConnectionString` | 改由机密配置提供 `ConnectionStrings__Cache`。手动转换为 StackExchange.Redis 语法并复核连接超时、命令超时和库号，例如 `127.0.0.1:6379,defaultDatabase=3,connectTimeout=3000,syncTimeout=3000`。旧的 `Cache:Redis` 对象会被拒绝 |
| `Prefix`、`InstanceName` | 为应用、环境与契约版本分配新 `Cache:Prefix`，支持 1 到 128 个 ASCII 字母、数字、点、短横线或下划线。内存默认 `local`，Redis 必填 |
| `Get<T>`、`ContainsKey` 和 `GetExpire` | 一次 `GetAsync<T>` 返回 `Found`、`Value` 和 `TimeToLive`。未命中时剩余时间为 null，可与缓存的 null 区分。命中会刷新滑动窗口 |
| `Set`、`Remove` | 分别使用 `SetAsync`、`RemoveAsync`。重复删除同一键成功。可传入单次 `CacheExpiration` 覆盖完整默认策略 |
| `SearchEx` 模糊搜索 | 改用 `await cache.SearchKeysAsync("product:*", limit: 100, cancellationToken: ct)`。搜索只返回当前前缀下的业务键，支持 `*`、`?` 及反斜杠转义 |

## 键格式与模糊搜索

内存与 Redis 共用 `<Prefix>:<原始业务键>` 格式。配置 `Cache:Prefix=orders` 后，`product:42` 的实际键名为 `orders:product:42`。只有配置前缀参与拼接。业务键按原文保留，避免在键名中放置令牌、口令或敏感个人信息。

从使用 SHA-256 键的预览版升级时，请选择未被其他应用占用的命名空间。避免使用与旧 `zstack:cache:v1:` 重叠的前缀。新版本不回读旧哈希键，旧缓存自然过期。新旧实例在滚动切换期间使用独立数据，需评估回源负载和旧缓存一致性。

```csharp
var products = await cache.SearchKeysAsync("product:*", limit: 50, cancellationToken: ct);
var accounts = await cache.SearchKeysAsync("user:100?", cancellationToken: ct);
var literal = await cache.SearchKeysAsync(@"item:\*", cancellationToken: ct);
```

- 模式区分大小写，匹配整个业务键。`*` 匹配零个或多个字符，`?` 匹配一个 Unicode 标量。`\*`、`\?`、`\\` 分别匹配原文的星号、问号和反斜杠。点、括号、方括号按原文匹配。空白模式会被拒绝，列举当前前缀下的键可显式传 `*`。
- 返回值是去重的业务键列表，默认最多 100 条，`limit` 必须大于零。返回的键可直接用于 `GetAsync`、`RemoveAsync`。搜索不读取 JSON、不刷新滑动时限。结果顺序不固定，也不提供并发快照或分页保证。
- 内存只遍历宿主独享的缓存。Redis 对精确模式使用 `EXISTS`，对模糊模式使用 `SCAN MATCH`。Redis 集群逐个扫描各主节点。达到上限立即停止，稀疏匹配仍可能遍历整个键空间。不要把任意搜索模式直接开放给外部请求。可通过取消令牌限制搜索时间。

## 读写和失败处理

```csharp
var key = $"tenant:{tenantId}:product:{productId}";
var product = await cache.GetOrCreateAsync(key,
    token => catalog.ReadAsync(tenantId, productId, token),
    new CacheExpiration(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(2)), ct);
```

- 保持租户键的组成方式无歧义。对不受信任的输入先做授权和长度限制。不同租户和不同数据类型使用不同的键。键区分大小写，写入前检查 UTF-8 有效性。内容以明文 JSON 保存。
- 内存和 Redis 都保存 System.Text.Json UTF-8 快照，读取不会返回原对象引用。按需在注册时用 `configure: o => o.Json.Converters.Add(...)` 配置转换器。注册后固定配置，所有共享宿主必须保持契约一致。Redis 使用单键 Hash，保存 `json`、`idle`、`until`，时间字段按毫秒计。修改契约时换前缀。
- 有效期默认 300 秒，最长 365 天。配置以整秒计，单次策略允许正整毫秒。滑动时限不能超过最长寿命。Redis 使用服务端时钟和单键脚本读写与续期。内存后端按条目大小估算 64 MiB 预算，容量不足时可能提前淘汰。
- 同一宿主的 `GetOrCreateAsync`、写入和删除按键排队。并发等待者各自响应取消，工厂异常或取消不会写入，下一位可重试。工厂内避免递归获取、更新或删除同一键。跨进程可能同时回源，工厂应可重复执行。跨宿主写入以 Redis 处理顺序为准。
- 连接和脚本错误向调用方传播，已发出的 Redis 命令无法撤回。JSON 不符合读取契约会抛出 `InvalidDataException`。请单独处理可恢复的后端故障，避免将损坏数据或工厂异常当作未命中。SqlSugar 查询缓存、WorkerId 租约和任务存储沿用各自实现。
- [轻推凭据](QingTui.md#选择凭据缓存)使用内存后端时在 `qt:*` 下保存加密快照。使用共享 Redis 时，宿主需显式提供加密密钥。`RedisLeaseCache` 使用独立的 `~<Prefix>:` 命名空间与发布时的租约校验。普通 `IZStackCache` 的通配符搜索不会返回其中的二进制记录或锁。

## 切换与回退

1. 依据[配置 Schema](../../schemas/cache.schema.json)核对前缀、库号、过期策略和序列化设置。对照[后端说明](../../src/ZStack.Caching.Redis/README.md)核对脚本权限。在隔离实例运行[实库测试](../../README.md#通用缓存示例与联调)。
2. 新前缀从空缓存启动。先切少量流量，必要时预热热点键。接入 `AddZStackOpenTelemetry` 后默认订阅 `ZStack.Caching`。监测 `zstack.cache.operations` 与 `zstack.cache.duration`，按 `cache.backend`、`cache.operation`、`cache.result` 区分命中、未命中、失败和取消。确认回源负载可接受后扩大流量。
3. 回退时切回旧应用制品及其配置。核实旧缓存仍与权威数据一致，必要时切换到新的空前缀并预热。保留其他模块与租户的数据，等待本版条目按自身期限过期。
