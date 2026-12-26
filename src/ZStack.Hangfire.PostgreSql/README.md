# ZStack.Hangfire.PostgreSql

在 .NET 10 或 .NET 11 宿主中使用 PostgreSQL 保存 Hangfire 任务。包引用 `ZStack.Hangfire`、`Hangfire.PostgreSql` 和 `Npgsql`。

## 接入

在机密配置中提供 `ConnectionStrings__Jobs`，明确指定 `Host` 和 `Database`。

```csharp
using Microsoft.Extensions.Configuration;
using ZStack.Hangfire;
using ZStack.Hangfire.PostgreSql;

var connection = builder.Configuration.GetConnectionString("Jobs")
    ?? throw new InvalidOperationException("缺少任务库连接串。");
builder.Services.AddZStackHangfirePostgreSql(connection, builder.Configuration.GetSection("Hangfire"),
    options => options.SchemaName = "orders_jobs");
```

存储注册已包含任务客户端。同一宿主只选择一种存储。执行节点另行注册任务和 `AddZStackHangfireServer()`。进度条、Serilog 和管理页均可独立选择。

## 初始化与升级

数据库需预先存在。本包默认关闭建表。第一次使用空任务库时，可让一个有权限的初始化节点在上面的回调中设置 `options.PrepareSchemaIfNecessary = true`，首次解析存储时由原生驱动准备结构。之后所有节点使用相同 Schema，关闭自动建表。单独管理业务实体与 Hangfire 内部表的迁移。

使用单个 Schema 名，允许字母、数字、下划线和连字符，最长 63 个 UTF-8 字节。原生 `PostgreSqlStorageOptions` 还可配置队列轮询、锁和不可见超时。修改配置前核对未处理任务和运行中作业，切换 Schema 不会自动搬迁历史记录。
