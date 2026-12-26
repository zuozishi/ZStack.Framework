# 迁移 SqlSugar 查询缓存

旧版通过进程级默认缓存共享查询结果。新应用先完成 [SqlSugar 注册与数据源迁移](SqlSugar.md)及[通用缓存迁移](Caching.md)，再决定是否把 `WithCache` 接到通用缓存。普通查询无需修改。默认的 `ZStack.SqlSugar` 仍在每个宿主中按数据源保存本地查询缓存。

## 1. 选择缓存范围

应用引用 [ZStack.SqlSugar.Caching](../../src/ZStack.SqlSugar.Caching/README.md) 和实际数据库驱动。预览包支持 .NET 10 与 .NET 11。内存方案如下。

```csharp
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using ZStack.Caching;
using ZStack.SqlSugar;
using ZStack.SqlSugar.Caching;

builder.Services.AddZStackSqlSugar(builder.Configuration.GetRequiredSection("DbConnection"));
builder.Services.AddZStackMemoryCache(configure: options => options.LifetimeSeconds = 120);
builder.Services.AddZStackSqlSugarQueryCache("orders-v1");
```

已经注册通用缓存的应用只需再注册查询缓存适配器。每个宿主只允许一个查询缓存注册。适配器使用 `DbConnectionOptions` 的客户端配置回调，保留本地映射、反射缓存及应用的 `ConfigureClient`。回调若自行替换 `DataInfoCacheService` 会覆盖适配器。

多实例应用可引用 [ZStack.Caching.Redis](../../src/ZStack.Caching.Redis/README.md)。引入 `using ZStack.Caching.Redis;`，把上面的内存注册替换为以下调用。连接串从部署环境或机密存储提供。

```csharp
builder.Services.AddZStackRedisCache(
    builder.Configuration.GetConnectionString("Cache")
        ?? throw new InvalidOperationException("请提供 Redis 连接。"),
    configure: options =>
    {
        options.Prefix = "orders-prod";
        options.LifetimeSeconds = 120;
    });
```

| 隔离条件 | 迁移时检查 |
|---|---|
| 内存后端 | 只在同一宿主内跨 DI 作用域共享。不同宿主各自回源及失效 |
| Redis | 仅将可以互读查询结果的实例指向同一 Redis、库号与 `Prefix`。环境和应用分开命名 |
| `scope` | 必填，区分大小写，1 到 128 个字符，无首尾空白或控制字符。数据库、可见范围或 JSON 契约变更时更换作用域 |
| `ConfigId` | 自动参与隔离。即便连接同一数据库，`Main` 和 `Sales` 也要分别失效。换库且沿用同一 `ConfigId` 时务必更换 `scope` 或 `Prefix` |
| 查询和结果类型 | 依赖 SqlSugar 生成的查询标识。权限、会话、当前时间或外部状态未体现在标识中时，避免共享缓存 |

`scope` 是宿主注册时的固定标识。不要使用连接串、凭证或外部请求直接提供的值。标识按作用域与逻辑数据源计算，连接串不参与计算。并行操作仍需使用独立的 DI 作用域。

## 2. 迁移查询与提交后的失效

下面的 `sources` 是当前作用域注入的 `ISqlSugarService`。`Order` 和 `order` 由应用提供。

```csharp
var sales = sources.Get("Sales");
var rows = await sales.Queryable<Order>().OrderBy(o => o.Id).WithCache(60).ToListAsync(ct);

await sales.ExecuteInTransactionAsync(async (db, token) =>
{
    await db.Updateable(order).ExecuteCommandAsync(token);
}, ct);

await sales.InvalidateQueryCacheAsync();
```

- 只为允许短暂陈旧的读操作调用 `WithCache`。`WithCache()` 默认使用通用缓存寿命和滑动策略。SqlSugar 设置正的 `MoreSettings.DefaultCacheDurationInSeconds` 后由其提供秒数。显式秒数采用固定寿命，1 到 31536000 秒，`int.MaxValue` 是 SqlSugar 的默认值标记。非正数直接回源，不读取或更新已有快照。同一查询命中时不会用新指定的寿命改写已有条目。
- 两个后端均通过 `CacheOptions.Json` 序列化独立快照。迁移前对照实体、投影、空值、时间、枚举和自定义转换器。`DataTable` 等无法按默认 System.Text.Json 契约往返的结果应避开 `WithCache`。结果明文存储。限制缓存访问权限及结果数据范围。
- 本地事务中的查询直接访问数据库。事务中进行原生查询缓存清理不会修改共享缓存。事务内或未启用适配器时调用 `InvalidateQueryCacheAsync` 会抛出 `InvalidOperationException`。事务回滚后无需失效。
- 成功提交后调用 `InvalidateQueryCacheAsync` 会移除当前数据源的版本标识。后续访问生成新的随机版本。每个查询在回源前固定版本，失效前已开始的读取仍可能收到旧结果，但延迟写回只会落到旧版本。旧条目按原寿命自然过期。操作不枚举 Redis 键，不影响同一前缀下的业务缓存、其他作用域或其他数据源。
- 数据库提交和缓存失效分开完成。应用可为失效单独设置超时，避免请求结束时已取消的令牌阻止失效。失效失败时单独重试或交由可靠的后台任务补偿。避免重复执行已成功提交的数据库写入。需要立即一致的路径直接读库。多库写入和其他进程写入需分别安排失效。

## 3. 核对原生清理和性能

`sqlsugar:v1:` 为适配器保留的通用缓存业务键前缀。显式作用域、数据源名和完整原生查询键使用 SHA-256 摘要。原始 SQL、参数、自定义查询后缀和连接串不会作为明文键写入。查询结果仍可能包含敏感字段。诊断沿用通用缓存的 `ZStack.Caching` 和数据访问的 `SqlSugar` 追踪源。

- SqlSugar 5.1.4.222 通过 `GetAllKey<string>()` 匹配 `.表名.` 后逐项删除。适配器仅为可识别的简单表名保留匹配片段，表名会出现在后端键名中。实体更新的 `RemoveDataCache()` 可以清理这类条目。原始 SQL、别名、复杂表标识符、子查询和按任意自定义后缀模糊删除均无法保证命中。升级 SqlSugar 后需复测。
- `GetAllKey` 仅列出当前版本的脱敏键。Redis 枚举使用 `SCAN`，大型实例上可能遍历大量键，也无法排除并发回填。`ContainsKey` 对生成的完整键使用精确查找。常规查询与显式版本失效都无需扫描。事务和并发场景统一使用提交后失效。
- `ICacheService` 只有同步调用，SqlSugar 在 `ToListAsync` 等路径也可能同步等待缓存并同步执行回源。适配器避免在调用方正阻塞的同步上下文中等待延续。原生接口没有取消令牌，查询缓存访问不会复用 `IAdo` 上一次命令的令牌。结合实际并发量、Redis 往返时间和客户端超时评估线程占用。
- 同一宿主按键合并查询回源。多实例仍可能同时读取数据库。后端连接、序列化、查询及失效错误传回应用。请监控失败率、读库负载和结果陈旧时间。

## 4. 验证与回退

[组合示例](../../samples/SqlSugarCacheDemo/Program.cs) 在 SQLite 上验证跨作用域快照、时间转换与主动失效。[测试](../../tests/ZStack.SqlSugar.Caching.Tests) 使用隔离的 SQLite 内存数据库。默认只需本地运行环境。

```powershell
dotnet test tests/ZStack.SqlSugar.Caching.Tests -c Release
dotnet run --project samples/SqlSugarCacheDemo -f net10.0 -c Release
```

需要 Redis 联调时，按[专用实例说明](../../README.md#通用缓存示例与联调)为当前进程设置 `ZSTACK_TEST_CACHE_REDIS_PORT`。只连接本机 `127.0.0.1` 的专用 Redis，库号为 11，使用随机前缀。重新运行测试，并给示例追加 `-- --redis`。验证时检查输出中包含 `backend: "redis"` 的用例。

回退时同步移除 `AddZStackSqlSugarQueryCache` 和仅适用于该包的失效调用，恢复应用原有的本地失效管理。保留其他通用缓存使用方的注册。多实例切换期间分别处理旧版本和新版本的写入影响，必要时先暂停相关查询缓存。若再次启用共享缓存，使用新作用域避免读回过时的快照。
