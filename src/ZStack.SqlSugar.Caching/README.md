# ZStack.SqlSugar.Caching

让显式调用 `WithCache` 的 SqlSugar 查询使用宿主注册的 `IZStackCache`。支持 .NET 10 和 .NET 11。包引用 `ZStack.SqlSugar` 与 `ZStack.Caching`。数据库驱动和可选的 `ZStack.Caching.Redis` 由应用安装。

## 注册

在通用宿主或 Web 宿主构建前注册数据访问、一个缓存后端及查询缓存适配器。

```csharp
using Microsoft.Extensions.Configuration;
using ZStack.Caching;
using ZStack.SqlSugar;
using ZStack.SqlSugar.Caching;

builder.Services.AddZStackSqlSugar(builder.Configuration.GetRequiredSection("DbConnection"));
builder.Services.AddZStackMemoryCache();
builder.Services.AddZStackSqlSugarQueryCache("orders-v1");
```

需要跨实例共享时，引用 `ZStack.Caching.Redis`，把上面的 `AddZStackMemoryCache()` 一行替换为以下代码，并引入 `using ZStack.Caching.Redis;`。

```csharp
builder.Services.AddZStackRedisCache(
    builder.Configuration.GetConnectionString("Cache")
        ?? throw new InvalidOperationException("请提供 Redis 连接。"),
    configure: options => options.Prefix = "orders-prod");
```

每个宿主只注册一次。`scope` 需显式提供，区分大小写，最多 128 个字符，不能带首尾空白或控制字符。Redis 共享范围由后端、前缀、`scope` 与数据源 `ConfigId` 共同确定。仅允许指向相同数据库、权限范围和 JSON 契约的应用共享。内存后端仅在同一宿主内共享。

## 读写

在独立作用域中注入 `ISqlSugarClient db`。下面假定应用已有映射实体 `Order` 以及待更新的 `order`。

```csharp
var rows = await db.Queryable<Order>().OrderBy(o => o.Id).WithCache(60).ToListAsync(ct);

await db.ExecuteInTransactionAsync(async (client, token) =>
{
    await client.Updateable(order).ExecuteCommandAsync(token);
}, ct);
await db.InvalidateQueryCacheAsync();
```

- `WithCache(60)` 固定缓存 60 秒。省略秒数时使用通用缓存默认策略，SqlSugar 配置的正数默认秒数优先。非正数绕过缓存。单次正数有效期上限为 365 天。
- 本地事务绕过查询缓存。提交成功后调用 `InvalidateQueryCacheAsync` 会切换当前数据源和作用域的缓存版本。旧结果及仍在执行的查询写回的旧版本结果按原期限过期。事务内调用会抛出异常。失效失败时数据库可能已提交，应用需单独重试失效。
- 普通查询与反射元数据不访问通用缓存。省略 `AddZStackSqlSugarQueryCache` 时，`WithCache` 继续使用基础包的本地查询缓存。
- 结果按通用缓存的 System.Text.Json 配置保存为明文快照。仅缓存可正确往返的结果类型。键使用查询摘要，部分键包含供 SqlSugar 原生清理匹配的简单表名。请保留 `sqlsugar:v1:` 业务键前缀。避免缓存敏感结果及根据当前用户授权过滤的查询。
- `ICacheService` 是同步接口，包括异步查询中的缓存调用。Redis 访问会占用调用线程。后端、序列化及回源错误会传回调用方。原生 `RemoveDataCache()` 需枚举键，支持范围取决于映射与 SqlSugar 键格式。对并发写入及复杂查询请在提交后显式失效。
