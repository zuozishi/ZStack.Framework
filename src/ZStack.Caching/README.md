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

- `SetAsync` 覆盖旧值，`GetAsync` 返回独立快照。`Found` 可区分未命中与缓存的 `null`、零和空串。一个键只能有一种 JSON 契约。
- 默认最长寿命 `LifetimeSeconds` 为 300 秒，`SlidingSeconds` 可选。单次 `CacheExpiration` 替换默认策略。滑动期限只能续到绝对上限。
- `GetOrCreateAsync` 在宿主内按键串行回源，工厂失败或取消后允许重试。工厂不要递归获取或修改同一键。写入和删除参与同一排队机制。
- 每个宿主独享约 64 MiB 容量预算，条目按字节估算，达到上限时可能被淘汰或无法驻留。服务不会覆盖现有的 `IMemoryCache`。
- 需要跨宿主共享时，改用 `ZStack.Caching.Redis` 的 `AddZStackRedisCache`。每个宿主只选择一种后端。
- 可通过注册参数 `configure: o => o.Json.Converters.Add(...)` 定制 System.Text.Json。注册时保存快照。`ZStack.Caching` 是追踪源与指标表名称。
