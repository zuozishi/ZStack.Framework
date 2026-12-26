# 迁移到 ZStack.SqlSugar

适用于从旧版 `ZStack.SqlSugar` 或 `ZStack.AspNetCore.SqlSugar` 迁移到 `rewrite` 开发线的应用。当前版本为 `11.0.0-preview.1`。运行库、示例和测试均支持 .NET 10 与 .NET 11。

## 先运行隔离示例

```powershell
dotnet run --project samples/SqlSugarDemo -f net10.0
dotnet test tests/ZStack.SqlSugar.Tests -c Release
pwsh -NoProfile -File ./eng/verify.ps1
```

[控制台示例](../../samples/SqlSugarDemo/Program.cs) 使用 SQLite 内存库和只读查询。测试在独立临时目录中建立样本库。完整验证脚本会在隔离缓存中还原本次构建的 NuGet 包，检查依赖并从发布目录之外执行示例。

## 1. 更换引用与注册入口

应用引用 `ZStack.SqlSugar` 和目标数据库的驱动。运行库使用 `SqlSugarCoreNoDrive`，SQLite 示例另行引用 `Microsoft.Data.Sqlite`。当前版本的 `SystemCommon` 会间接带入 SQL Server 客户端依赖。[运行时联调项目](../../tests/ZStack.SqlSugar.IntegrationTests) 使用 `Microsoft.Data.Sqlite`、`Microsoft.Data.SqlClient`、`MySqlConnector`、`Npgsql` 和 `Oracle.ManagedDataAccess.Core`。具体版本与 Oracle 的 Pkcs 依赖见 [集中版本清单](../../Directory.Packages.props)。应用只需安装所选驱动。

```csharp
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using ZStack.SqlSugar;

builder.Services.AddZStackSqlSugar(builder.Configuration.GetRequiredSection("DbConnection"));
```

无需引用 Web 包，控制台和 Web 应用使用相同入口。使用目录默认值的项目先调用 `builder.AddZStackDirectoryDefaults()`，再选择配置节。配置对象、仓储和扩展方法均在 `ZStack.SqlSugar` 命名空间。

## 2. 确认数据源和表的归属

示例中的两个文件必须已由部署流程准备好。相对 SQLite 路径按进程工作目录解析，生产部署建议使用明确的绝对路径。敏感连接串通过部署环境或机密存储提供，例如 `DbConnection__ConnectionConfigs__0__ConnectionString`。

```json
{
  "DbConnection": {
    "CommandTimeOut": 30,
    "ConnectionConfigs": [
      {
        "ConfigId": "Main",
        "DbType": "Sqlite",
        "ConnectionString": "Data Source=system.db;Mode=ReadOnly"
      },
      {
        "ConfigId": "Sales",
        "DbType": "Sqlite",
        "ConnectionString": "Data Source=sales.db;Mode=ReadWrite",
        "DbSettings": { "EnableUnderLine": true }
      }
    ]
  }
}
```

| 旧行为或字段 | 迁移操作 |
|---|---|
| 省略 `ConfigId` 时绑定结果不一致 | 单项默认 `Main`，多项必须显式命名。按原名区分大小写查找，拒绝两个只差大小写的名称。仅有 `Sales` 时直接使用命名库 |
| 单例 `ISqlSugarClient` 和 `DbRepository<T>` | 改为在请求、消息或作业的独立作用域内注入。并行操作各自创建作用域 |
| `ISqlSugarService.Get` 返回 `SqlSugarScope` | 现在返回当前作用域的 `ISqlSugarClient`。主库可直接注入，命名库用 `Get("Sales")` |
| `TryGet` 的空参数和非空参数行为不同 | `Contains` 只查定义。`TryGet` 对已配置库按需创建，缺配置返回 false，初始化失败向上抛出并允许再次尝试 |
| 系统表和租户表先取主库再切库 | 仓储优先使用 `[SysTable]`，其次为 `[Tenant("Sales")]`，其他实体使用主库。客户端直接查询不会自动换库 |
| `DbSettings.EnableUnderLine` | 保留该开关。核对带 `SugarTable`、`SugarColumn` 的表和列，尤其是缩写、显式名称和忽略字段 |
| `DbSettings.EnableInitDb`、`TableSettings`、`SeedSettings` | 从运行时配置移除。建库、建表、分表、增量更新和种子均需单独部署 |
| `AopSettings` | 每个数据源单独配置主键、创建时间、更新时间和慢 SQL，默认关闭。自定义审计在调用方的作用域中注册 |
| `SnowId`、`IdGenerator` | 旧选项不会自动导入。按历史布局和写入方选择应用自有发号器、固定 WorkerId 或 Redis 租约 |
| `OnSqlSugarClientConfigure` 与自定义初始化器 | 用 `services.Configure<DbConnectionOptions>` 设置 `ConfigureClient`，只做客户端设置。每个作用域可能再次执行 |
| `SqlSugarPagedList<T>.Cast` | 使用 `ToPagedListAsync(1, 20, row => new { row.Id }, ct)` 在数据库投影，或在应用层映射 |

[配置 Schema](../../schemas/sqlsugar.schema.json) 列出支持的字段。`DbConnection` 下的未知字段会阻止启动。命令超时以秒计，默认 30，必须大于零。配置启动后保持不变，更换连接串需重启宿主。配置校验不会尝试连接数据库，连通性应由应用的就绪检查单独验证。

### 对象写入与发号

在需要的 `ConnectionConfigs` 元素中加入以下设置。时间字段使用区分大小写的 CLR 属性名。慢命令阈值以毫秒计，达到阈值时记录警告事件 `1001`，默认日志不含 SQL 和参数。

```json
{
  "AopSettings": {
    "EnableIdAutoFill": true,
    "CreateTimeFields": ["CreatedUtc"],
    "UpdateTimeFields": ["UpdatedUtc"],
    "EnableSlowSqlLog": true,
    "SlowSqlTime": 5000
  }
}
```

非自增的空 `Guid` 和字符串主键可直接补值。需要生成 `long` 主键时，在构建宿主前注册 `SqlSugarLongIdGenerator`。以下示例引用 [ZStack.Ids](../../src/ZStack.Ids/README.md)，编号 17 必须由部署方保证独占。

```csharp
using ZStack.Ids;
using ZStack.SqlSugar;
using Microsoft.Extensions.DependencyInjection;

builder.Services.AddZStackIds(workerId: 17);
builder.Services.AddScoped<SqlSugarLongIdGenerator>(sp =>
{
    var generator = sp.GetRequiredService<IIdGenerator>();
    return _ => generator.NextId();
});
```

- 先核对历史时间基准、位宽与 ID 范围。新布局默认从 2024-01-01 UTC 起算，时间、节点、序列分别为 41、10、12 位。固定节点重启前，时钟必须越过该节点上一次使用的毫秒。
- 需动态分配节点时，将 `AddZStackIds` 换成 [Redis 租约注册](../../src/ZStack.Ids.Redis/README.md)，由宿主提供连接及同一 ID 空间共用的键前缀。启动成功后才能发号。续租失败或本地期限到达时停止发号。保留 Redis 租约状态和数据库唯一约束，禁止切回共用固定编号。
- 自动主键和时间适用于对象写入。插入保留已有值，更新保留创建时间并刷新更新时间。自定义操作人字段使用 [SqlSugarEntityAudit](../../src/ZStack.SqlSugar/README.md#对象写入与慢命令)。原始 SQL、表达式更新和批量导入需单独处理。

## 3. 在单个作用域执行事务

以下代码假设业务已经定义映射到 `Sales` 的 `Order`，当前请求提供 `id` 和 `ct`。库名必须来自可信路由，应用先验证调用方的租户权限。

```csharp
var sales = sources.Get("Sales");
await sales.ExecuteInTransactionAsync(async (client, token) =>
{
    await client.Insertable(new Order { Id = id }).ExecuteCommandAsync(token);
}, ct);
```

`sources` 是作用域内注入的 `ISqlSugarService`。同一作用域、同一数据源的仓储会参与上述事务。操作失败或提交前取消会回滚。禁止嵌套调用该方法，多个数据源之间不会自动建立分布式事务。提交结果因通信中断而不确定时，先按业务幂等键核对结果。

- 仅 `WithCache` 查询使用结果缓存，默认在进程内共享。选装 [ZStack.SqlSugar.Caching](SqlSugar.Caching.md) 可接入通用内存缓存或 Redis。事务中绕过共享缓存，提交后由应用处理旧缓存失效。按不同用户或权限过滤的结果应避免共享缓存。
- 默认诊断只记录逻辑库名、操作类型、结果与耗时。日志类别 `ZStack.SqlSugar.Command`，追踪源 `SqlSugar`。若回调替换 AOP 或另行记录驱动异常，需重新验证脱敏。
- [回归测试](../../tests/ZStack.SqlSugar.Tests) 覆盖首次解析、失败重试、事务、多宿主与多库隔离、缓存、实体映射、分页与诊断。应用仍需对实际驱动验证事务隔离级别、字段精度和排序规则。

## 4. 部署结构和种子

[`zstack-db`](../../tools/ZStack.Database.Deploy/README.md) 是独立的 .NET 工具。准备部署专用的可写连接配置，沿用应用的 `ConfigId`。脚本与 `DatabaseDeployment` 清单可以一起纳入版本控制，连接文件可单独通过 `--config` 提供。工具以连接文件目录解析相对库路径，以清单目录解析脚本。跨目录运行时建议使用绝对库路径。

在仓库根目录用[示例](../../samples/DatabaseDeployment/deploy.json)试跑。实际接管旧库时，先在副本核对既有对象和种子，编写对应的起始迁移。工具不推断旧版初始化开关已执行的内容。

```powershell
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config samples/DatabaseDeployment/deploy.json
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config samples/DatabaseDeployment/deploy.json --source Sales
```

确认目标及备份后，使用 `apply` 部署单个库。首次创建文件另加 `--create`。使用 `status` 核对版本，按需重启应用或清除已变更数据的查询缓存。已提交脚本保持不变，新增分表、结构和种子修订都应追加新版本。工具对已提交变更不提供自动降级。

也可以使用 [CodeFirst 清单](../../samples/DatabaseDeployment/codefirst.json)，通过 `--assembly` 指定可信的实体 DLL。按完整类型名列出带 `SugarTable` 的实体。版本 1 创建新表，版本 2 播种，版本 3 添加索引。[增量清单](../../samples/DatabaseDeployment/incremental.json) 演示如何保留旧实体，用 `AddColumns` 向本清单已建表追加普通可空列，再通过 `Seed` 读取最新实体的静态 `IReadOnlyList<T> Rows`。默认只补缺失行，`Upsert` 仅修改 `UpdateColumns` 显式指定的非主键列。计划与历史校验也会执行属性取值，种子来源必须可信、确定且无副作用。重命名、删列、类型更改和约束变更继续追加 SQL。

PostgreSQL、SQL Server、MySQL 和 Oracle 使用已有数据库。用 `--connection-env` 传入保存完整连接串的环境变量名称。服务端 `plan` 仅列出版本，不试跑 SQL。MySQL 和 Oracle 需显式指定 `--allow-non-transactional` 并准备部分提交的恢复方案。[各库差异](../../tools/ZStack.Database.Deploy/README.md)列出会话锁、版本记录和联调限制。切换前在独立空库运行[部署与运行时联调](../../README.md#实库验证)，按实际驱动核对回滚、租户路由、时间精度和种子内容。

## 5. 切换与回退

1. 保留旧程序及其配置。记录每个库的逻辑名称、表归属、驱动、主键来源、写入方和部署脚本版本。先核对建表、种子及 ID 相关开关。
2. 在脱敏副本上进行只读对照，核对记录数、分页顺序、字段映射、空值和租户隔离。使用计划中的数据库驱动单独验证回滚与异常处理。
3. 写入切换前停止旧写入方并确认在途事务结束。若主键冲突、写入目标不一致或出现跨租户结果，停止新写入并保留记录用于核对。
4. 按业务幂等键核对已提交记录与未完成任务。确认旧版本能读取新增数据后，恢复旧程序及原配置并核对写入方。不要把应用回退视为数据库结构或数据回滚。
