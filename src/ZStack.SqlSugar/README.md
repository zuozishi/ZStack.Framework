# ZStack.SqlSugar

在通用宿主、Worker 或 ASP.NET Core 应用中显式注册 SqlSugar。支持 .NET 10 和 .NET 11。应用选择实际使用的数据库驱动。以 SQLite 为例，安装 `ZStack.SqlSugar` 和对应目标框架的 `Microsoft.Data.Sqlite`。

## 金仓 KingbaseES

PG、Oracle、SQL Server 兼容模式统一使用金仓原生连接。宿主引用 `SqlSugarCore.Kdbndp` 9.3.8.413，将下例的 `DbType` 改为 `Kdbndp`，并通过机密配置提供连接串，例如 `Host=127.0.0.1;Port=54321;Database=orders;Username=app;Search Path=public`。框架保留映射的表名和列名大小写。对于用未加引号的 SQL 创建的小写对象，请显式映射小写名称或启用下划线映射。

PG 和 Oracle 兼容模式已在 V9R1 的 `public` 架构验证。SQL Server 兼容模式使用 V9R4，将连接串中的架构改为 `Search Path=dbo`。V9R1 SQL Server 模式缺少当前驱动绑定整数等参数所需的类型。SQL Server 模式中 `timestamp` 表示行版本，手写日期列使用 `timestamp without time zone`。Oracle 模式需注意空字符串可能被数据库视为 NULL。

## 启用数据访问

在 `appsettings.json` 中配置一个数据源。文件库必须已经存在。生产连接字符串通过部署环境提供。

```json
{
  "DbConnection": {
    "CommandTimeOut": 30,
    "ConnectionConfigs": [
      {
        "DbType": "Sqlite",
        "ConnectionString": "Data Source=orders.db;Mode=ReadWrite"
      }
    ]
  }
}
```

```csharp
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SqlSugar;
using ZStack.SqlSugar;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddZStackSqlSugar(builder.Configuration.GetRequiredSection("DbConnection"));

using var host = builder.Build();
await host.StartAsync();
try
{
    await using var scope = host.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
    var page = await db.Queryable<Order>().OrderBy(o => o.Id).ToPagedListAsync(1, 20);
    Console.WriteLine(page.Total);
}
finally
{
    await host.StopAsync();
}

[SugarTable("orders")]
public sealed class Order
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }
}
```

## 数据源与作用域

- 单项可省略 `ConfigId`，默认名为 `Main`。多项必须显式指定，禁止重复或仅大小写不同。查找区分大小写。只配置命名库时，无需提供 `Main`。
- 直接注入 `ISqlSugarClient` 获取主库。注入 `ISqlSugarService` 后，`Get("Sales")` 按名称取库。`Contains` 只查配置。`TryGet` 在缺少配置时返回 false，客户端创建错误会继续抛出。
- `DbRepository<T>` 继承 `SimpleClient<T>`。`[SysTable]` 优先选主库，其次按 `[Tenant("Sales")]` 选择命名库，未标注的实体使用主库。直接调用 `db.Queryable<T>()` 使用当前客户端。
- 每个作用域按需创建客户端。同一库的仓储与客户端共享本地事务。容器负责释放，禁止把客户端保存在单例中。并行操作分别使用独立作用域。
- `IsAutoCloseConnection` 默认开启。SQLite 的 `:memory:` 数据库若需在多条命令间保留数据，请关闭自动断连。文件连接省略模式时使用 `ReadWrite`，允许 `ReadOnly`，拒绝自动建库模式及 `file:` URI。
- `DbSettings:EnableUnderLine` 默认关闭。开启后对没有显式名称的 `[SugarTable]` 和 `[SugarColumn]` 使用下划线命名，保留显式映射。其他客户端设置可通过 `services.Configure<DbConnectionOptions>` 设置 `ConfigureClient` 回调。回调可能因不同作用域多次执行。

## 对象写入与慢命令

在需要的 `ConnectionConfigs` 项内加入 `AopSettings`。以下示例开启主键、时间和慢命令处理。所有功能默认关闭。

```json
{
  "DbType": "Sqlite",
  "ConnectionString": "Data Source=orders.db;Mode=ReadWrite",
  "AopSettings": {
    "EnableIdAutoFill": true,
    "CreateTimeFields": ["CreatedAt"],
    "UpdateTimeFields": ["UpdatedAt"],
    "EnableSlowSqlLog": true,
    "SlowSqlTime": 5000
  }
}
```

- `Insertable(entity)` 只给缺少值的非自增主键赋值。`Guid` 及可空类型使用新 GUID，空字符串使用无连字符的 32 位 GUID。`long` 及可空类型在值为 0 或 null 时调用 `SqlSugarLongIdGenerator`。缺少生成器、返回非正数或发号失败会中止写入。数据库自增、序列、服务器表达式及忽略字段由各自的映射控制。
- 时间字段按 **CLR 属性名** 区分大小写匹配，支持 `DateTime`、`DateTimeOffset` 及其可空类型。插入时只补 null 或默认值。`Updateable(entity)` 忽略创建时间并刷新更新时间。两份名单不能重叠。赋值使用作用域中 `TimeProvider` 的 UTC 时间，未注册时使用 `TimeProvider.System`。数据库的时区与精度需配合目标驱动验证。
- 应用可为每个作用域注册 `SqlSugarEntityAudit`，在普通可写字段设置当前操作人等业务值。回调按注册顺序执行，收到逻辑库名、原始属性值和 SqlSugar 的 `DataFilterModel`。内置时间字段与主键不会交给审计回调。
- SqlSugar 在构造对象命令时就可能触发回调，构建 SQL、带列筛选的更新等操作也可能使用临时对象。回调应仅负责给字段赋值，不应据此推断写入成功。表达式 `SetColumns`、原始 SQL、批量导入等路径必须自行明确写入列。自定义 `ConfigureClient` 如替换 `DataExecuting` 或日志事件，也会覆盖对应的内置处理。

在 `builder.Build()` 之前注册长整型生成器。下面使用应用另行注册的 `ZStack.Ids.IIdGenerator`，数据访问包没有对发号包的强制依赖。

```csharp
builder.Services.AddScoped<SqlSugarLongIdGenerator>(sp =>
{
    var ids = sp.GetRequiredService<ZStack.Ids.IIdGenerator>();
    return source => ids.NextId();
});
```

如应用提供 `ICurrentUser` 且 `Id` 为 `long`，可按以下方式设置 `UpdatedBy`。

```csharp
builder.Services.AddScoped<SqlSugarEntityAudit>(sp =>
{
    var user = sp.GetRequiredService<ICurrentUser>();
    return (source, value, field) =>
    {
        if (field.PropertyName == "UpdatedBy" &&
            field.EntityColumnInfo.PropertyInfo.PropertyType == typeof(long))
        {
            field.SetValue(user.Id);
        }
    };
});
```

`EnableSlowSqlLog` 开启后，耗时达到 `SlowSqlTime` 毫秒的命令产生一次 `Warning` 日志，事件号 `1001`，名称 `SlowCommand`。追踪标记 `zstack.sql.slow=true` 与 `zstack.sql.threshold_ms`。阈值必须为正数，默认 5000 毫秒。日志和追踪不包含原始 SQL、参数、连接字符串或异常对象。

## 本地事务与分页

```csharp
await db.ExecuteInTransactionAsync(async (client, ct) =>
{
    await client.Insertable(new Order { Id = 42 }).ExecuteCommandAsync(ct);
}, cancellationToken);
```

操作成功才提交。异常或提交前取消会回滚。嵌套事务会被拒绝。跨库一致性由业务负责。分页从第 1 页开始，支持 `ToPagedList`、`ToPagedListAsync` 和表达式投影。调用方应提供稳定排序。

## 运行边界

启动时校验配置，配置变更需重启。启动和首次取库不会建库、改表或播种。自动赋值按数据源启用，框架不会配置全局雪花发号器。发布时可单独使用 `ZStack.Database.Deploy` 工具（`zstack-db`）执行版本化 CodeFirst 建表和 SQL。部署驱动只随工具安装，应用仍自行选用运行时驱动。

查询缓存需要显式调用 `WithCache`。默认在同一宿主的同一数据源共享进程内缓存。本地事务中的查询绕过共享缓存，未提交的数据不会写入缓存。提交后由应用负责缓存失效管理。

若需让结果使用通用内存缓存或 Redis，另装 `ZStack.SqlSugar.Caching`，注册通用缓存后调用 `services.AddZStackSqlSugarQueryCache("orders-v1")`。启用此适配器后，提交成功再执行 `await db.InvalidateQueryCacheAsync(ct)`，使当前作用域和数据源的查询缓存失效。反射元数据仍在本机。

命令日志类别为 `ZStack.SqlSugar.Command`，追踪源为 `SqlSugar`。模块只记录操作类型、逻辑库名、耗时、结果和慢命令阈值。驱动异常会传回调用方，应用自定义日志和异常响应需单独控制敏感字段。
