# ZStack.Caching

在 Console、Worker 或 Web 应用中缓存可重新生成的 JSON 数据。该包内置宿主级内存后端，独立于 Web、Redis 和 OpenTelemetry SDK。

```csharp
using ZStack.Caching;

builder.Services.AddZStackMemoryCache(builder.Configuration.GetSection("Cache"));
```

通过构造函数注入 `IZStackCache`。以下示例中的 `ct` 是调用方取消令牌。

```csharp
var item = await cache.GetOrCreateAsync("product:42", ct => LoadProductAsync(42, ct),
    new CacheExpiration(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(2)), ct);
var result = await cache.GetAsync<Product>("product:42", ct);
if (result.Found)
{
    Console.WriteLine(result.TimeToLive);
}
await cache.RemoveAsync("product:42", ct);
```

## 搜索业务键

```csharp
var keys = await cache.SearchKeysAsync("product:*", limit: 50, cancellationToken: ct);
var matches = await cache.SearchKeysAsync("order:2026-??", cancellationToken: ct);
```

`*` 匹配零个或多个字符，`?` 匹配一个 Unicode 标量。模式区分大小写并匹配整个业务键。`\*`、`\?` 和 `\\` 匹配字面量，其他符号按原文匹配。搜索返回去掉配置前缀的键，可直接传给 `GetAsync` 或 `RemoveAsync`。结果顺序不固定，默认最多 100 个，`limit` 须为正数。搜索不延长滑动有效期。

后端键名为 `<Prefix>:<业务键>`。例如配置 `Prefix=orders` 后，`product:42` 存为 `orders:product:42`。业务键以原文保存，不要把口令、令牌等机密信息写入键名。升级时旧哈希键按原有效期自然过期。

## 使用约定

- `SetAsync` 覆盖旧值，`GetAsync` 返回独立快照。`Found` 可区分未命中与缓存的 `null`、零和空串。一个键只能有一种 JSON 契约。
- 默认最长寿命 `LifetimeSeconds` 为 300 秒，`SlidingSeconds` 可选。单次 `CacheExpiration` 替换默认策略。滑动期限只能续到绝对上限。
- `GetOrCreateAsync` 在宿主内按键串行回源，工厂失败或取消后允许重试。工厂不要递归获取或修改同一键。写入和删除参与同一排队机制。
- 每个宿主独享约 64 MiB 容量预算，条目按字节估算，达到上限时可能被淘汰或无法驻留。服务不会覆盖现有的 `IMemoryCache`。
- 需要跨宿主共享时，改用 `ZStack.Caching.Redis` 的 `AddZStackRedisCache`。每个宿主只选择一种后端。
- 可通过注册参数 `configure: o => o.Json.Converters.Add(...)` 定制 System.Text.Json。注册时保存快照。`ZStack.Caching` 是追踪源与指标表名称。
- `cache.IsMemoryCache()` 仅对内置进程内后端返回 true。轻推复用该后端时会保存加密的 `qt:*` 快照。共享凭据使用 `ZStack.QingTui.Redis` 的专用租约和密文存储。
