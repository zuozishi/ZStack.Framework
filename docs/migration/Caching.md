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
| `SearchEx` 模糊搜索 | 通用接口只按确切键操作。需要批量失效时由业务维护索引，或切换契约前缀并等待旧条目过期。避免遍历或清空共享 Redis |

## 读写和失败处理

```csharp
var key = $"tenant:{tenantId}:product:{productId}";
var product = await cache.GetOrCreateAsync(key,
    token => catalog.ReadAsync(tenantId, productId, token),
    new CacheExpiration(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(2)), ct);
```

- 保持租户键的组成方式无歧义。对不受信任的输入先做授权和长度限制。不同租户和不同数据类型使用不同的键。键区分大小写。后端使用 `zstack:cache:v1:<Prefix>:<SHA-256 小写十六进制>`，摘要输入为严格 UTF-8 编码的业务键。摘要只隔离键名，内容仍为明文 JSON。
- 内存和 Redis 都保存 System.Text.Json UTF-8 快照，读取不会返回原对象引用。按需在注册时用 `configure: o => o.Json.Converters.Add(...)` 配置转换器。注册后固定配置，所有共享宿主必须保持契约一致。Redis 使用单键 Hash，保存 `json`、`idle`、`until`，时间字段按毫秒计。修改契约时换前缀。
- 有效期默认 300 秒，最长 365 天。配置以整秒计，单次策略允许正整毫秒。滑动时限不能超过最长寿命。Redis 使用服务端时钟和单键脚本读写与续期。内存后端按条目大小估算 64 MiB 预算，容量不足时可能提前淘汰。
- 同一宿主的 `GetOrCreateAsync`、写入和删除按键排队。并发等待者各自响应取消，工厂异常或取消不会写入，下一位可重试。工厂内避免递归获取、更新或删除同一键。跨进程可能同时回源，工厂应可重复执行。跨宿主写入以 Redis 处理顺序为准。
- 连接和脚本错误向调用方传播，已发出的 Redis 命令无法撤回。JSON 不符合读取契约会抛出 `InvalidDataException`。请单独处理可恢复的后端故障，避免将损坏数据或工厂异常当作未命中。普通缓存只保存可恢复的业务数据。SqlSugar 查询缓存、WorkerId 租约、任务存储和轻推凭据沿用各自实现。

## 切换与回退

1. 依据[配置 Schema](../../schemas/cache.schema.json)核对前缀、库号、过期策略和序列化设置。对照[后端说明](../../src/ZStack.Caching.Redis/README.md)核对脚本权限。在隔离实例运行[实库测试](../../README.md#通用缓存示例与联调)。
2. 新前缀从空缓存启动。先切少量流量，必要时预热热点键。接入 `AddZStackOpenTelemetry` 后默认订阅 `ZStack.Caching`。监测 `zstack.cache.operations` 与 `zstack.cache.duration`，按 `cache.backend`、`cache.operation`、`cache.result` 区分命中、未命中、失败和取消。确认回源负载可接受后扩大流量。
3. 回退时切回旧应用制品及其配置。核实旧缓存仍与权威数据一致，必要时切换到新的空前缀并预热。保留其他模块与租户的数据，等待本版条目按自身期限过期。
