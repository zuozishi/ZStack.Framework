# ZStack.SqlSugar

在通用宿主、Worker 或 ASP.NET Core 应用中显式注册 SqlSugar。支持 .NET 10 和 .NET 11。应用选择实际使用的数据库驱动。以 SQLite 为例，安装 `ZStack.SqlSugar` 和对应目标框架的 `Microsoft.Data.Sqlite`。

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

## 本地事务与分页

```csharp
await db.ExecuteInTransactionAsync(async (client, ct) =>
{
    await client.Insertable(new Order { Id = 42 }).ExecuteCommandAsync(ct);
}, cancellationToken);
```

操作成功才提交。异常或提交前取消会回滚。嵌套事务会被拒绝。跨库一致性由业务负责。分页从第 1 页开始，支持 `ToPagedList`、`ToPagedListAsync` 和表达式投影。调用方应提供稳定排序。

## 运行边界

启动时校验配置，配置变更需重启。不会自动建库、更新结构、播种、填充 ID 或配置全局雪花发号器。字段赋值和主键策略由业务与数据库决定。发布时可单独使用 `ZStack.Database.Deploy` 工具（`zstack-db`）执行版本化 CodeFirst 建表和 SQL。部署驱动只随工具安装，应用仍自行选用运行时驱动。

查询缓存需要显式调用 `WithCache`，同一宿主的同一数据源共享进程内缓存。本地事务中的查询绕过共享缓存，未提交的数据不会写入缓存。提交后由应用负责缓存失效管理。

命令日志类别为 `ZStack.SqlSugar.Command`，追踪源为 `SqlSugar`。模块只记录操作类型、逻辑库名、耗时和结果。驱动异常会传回调用方，应用自定义日志和异常响应需单独控制敏感字段。
