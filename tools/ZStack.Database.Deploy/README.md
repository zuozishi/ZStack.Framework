# ZStack.Database.Deploy

`zstack-db` 面向 .NET 10 和 .NET 11。它按版本运行 SqlSugar CodeFirst 和 SQL，每次只处理一个 `ConfigId`。部署流程负责建表、分表、结构升级和种子。Web API 和 Console 启动不执行迁移。

## 选择数据库

| `DbType` | 目标 | `plan` | `apply` 的互斥和提交方式 |
|---|---|---|---|
| `Sqlite` | 普通文件 | 在内存副本执行并验证提交 | 先取得写锁，整批事务。新文件需要 `--create` |
| `PostgreSQL` | 已有库的 `public` 架构 | 只读核对版本 | 事务级 advisory lock，整批事务 |
| `Kdbndp` | KingbaseES PG、Oracle、SQL Server 兼容模式，已有库 | 只读核对版本 | 事务级 advisory lock，整批事务 |
| `SqlServer` | 已有库，使用默认架构为 `dbo` 的用户 | 只读核对版本 | 事务级 `sp_getapplock`，整批事务 |
| `MySql` | 已有库，使用 MySqlConnector | 只读核对版本 | `GET_LOCK` 会话锁，逐版本登记未完成状态 |
| `Oracle` | 当前用户的既有架构，需有 `DBMS_LOCK` 执行权限 | 只读核对版本 | `DBMS_LOCK.REQUEST` 会话锁，逐版本登记未完成状态 |

`status` 只检查历史和版本指纹。服务端 `plan` 的 `listed` 表示待执行，**不会执行 SQL、校验脚本语法或尝试建表**。在隔离副本演练后再部署。SQLite 的 `planned` 表示已在内存试跑，全库快照需足够内存。实际部署会在锁内重新检查历史，预览不保留锁。

金仓使用内置的 `SqlSugarCore.Kdbndp` 驱动。将 `DbType` 设为 `Kdbndp`，连接串明确指定 `Host`、`Port`（通常为 54321）和 `Database`，通过 `--connection-env` 传入凭据。实体映射保留标识符大小写，建议显式映射小写表名和列名，方便与未加引号的 SQL 混用。

部署前根据服务端的 `database_mode` 和当前架构进行检查。PG、Oracle 模式使用默认的 `public`。SQL Server 模式请使用 V9R4 并显式设置 `Search Path=dbo`。V9R1 SQL Server 模式缺少驱动所需的 `sys.bigint`，工具会在迁移前拒绝该连接。每个架构独立记录迁移历史，请保持应用和部署连接的目标架构一致。

金仓的三种模式均使用事务式部署。手写 SQL 应符合目标库的实际方言。SQL Server 模式下请用 `timestamp without time zone` 存储日期时间，单独的 `timestamp` 表示行版本。CodeFirst 和 AddColumns 已为默认的 `DateTime` 映射处理此差异。

## 运行仓库示例

从仓库根目录运行。只需查看计划时执行前四行。后两行会在示例目录创建 `codefirst.db`，然后核对历史。

```powershell
dotnet build samples/DatabaseDeployment/Models -c Release -f net10.0
$model = 'samples/DatabaseDeployment/Models/bin/Release/net10.0/DeploymentModels.dll'
$config = 'samples/DatabaseDeployment/codefirst.json'
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config $config --assembly $model
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- apply --config $config --assembly $model --create
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- status --config $config --assembly $model --json
```

从本地包运行时，先执行 `pwsh -NoProfile -File ./eng/verify.ps1`，再把工具安装到独立目录。下面演示原有 SQL 清单，无需实体程序集。

```powershell
dotnet tool install ZStack.Database.Deploy --tool-path ./artifacts/db-tools --version 11.0.0-preview.1 --source ./artifacts/packages
$db = './artifacts/db-tools/zstack-db'
$config = 'samples/DatabaseDeployment/deploy.json'
& $db plan --config $config --to 2
& $db apply --config $config --to 2 --create
& $db plan --config $config
& $db apply --config $config
& $db status --config $config --json
& $db plan --config $config --source Sales
& $db apply --config $config --source Sales --create
```

主库 `system.db` 的版本 1 和 2 建表并播种，版本 3 增加订单状态列和索引，版本 4 修订种子。`sales.db` 独立创建 `orders_202601`、`orders_202602` 及索引。重复执行会跳过已登记版本。不同数据库之间不共享事务。

## CodeFirst 与 SQL 混合清单

`--config` 指定含 `DbConnection` 的 JSON。`DatabaseDeployment` 可放在同一文件，也可用 `--manifest` 指向另一个 JSON 根节点。下例使用已有 PostgreSQL 库。连接文件中的空连接串需用 `--connection-env` 覆盖。

```json
{
  "DbConnection": {
    "ConnectionConfigs": [
      { "ConfigId": "Main", "DbType": "PostgreSQL", "ConnectionString": "" }
    ]
  },
  "DatabaseDeployment": {
    "Main": [
      { "Version": 1, "CodeFirst": ["DeploymentModels.CategoryV1"] },
      { "Version": 2, "Script": "categories/002_seed.sql" },
      { "Version": 3, "Script": "categories/003_index.sql" }
    ]
  }
}
```

```csharp
using SqlSugar;

namespace DeploymentModels;

[SugarTable("categories")]
public sealed class CategoryV1
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "label", Length = 80)]
    public string Label { get; set; } = "";
}
```

运行 `zstack-db plan --config deploy.json --assembly DeploymentModels.dll --connection-env DEPLOY_DB`。由部署环境提供 `DEPLOY_DB` 完整连接串，变量不存在时终止。工具不合并宿主的环境变量、配置目录或机密存储。使用的数据库账户应仅拥有目标库所需权限。

- 每版从 `CodeFirst`、`AddColumns`、`Seed`、`Script` 中选择一项，版本号为严格递增的正整数，可以跳号。仅处理 `--source` 选定的配置，默认 `Main`。单项可省略 ID，多项必须显式命名，禁止仅大小写不同的重复名称。仅有租户库时直接指定其名称。
- `--assembly` 只接受显式提供的可信 DLL。加载程序集可能执行代码，`status` 和 `plan` 也需要信任该 DLL 和依赖。按完整类型名列出公开的非抽象、非泛型 `[SugarTable]` 实体，随程序集提供依赖。请使用兼容的 SqlSugar 版本和目标框架。不会扫描其他程序集。
- 使用 `SqlSugar.CodeFirst.InitTables` 在当前部署连接上创建新表。尊重 `SugarColumn`、`DbSettings.EnableUnderLine` 及 `SysTable` 优先于 `Tenant` 的归属规则。表名和列名限 1 至 63 个 ASCII 字母、数字、下划线，禁止数字开头及保留前缀 `__zstack_`、`sqlite_`。为跨库兼容，推荐显式小写名称。不同驱动的类型、默认值、索引和自增行为需实库验证。
- `CodeFirst` 只用于首次建表，同一张表只能使用一次。遇到已存在的目标表会拒绝自动同步。保留已部署版本的实体及其映射，例如 `CategoryV1`。不要把会频繁变动的业务类直接当作历史快照。
- SQL 相对清单目录解析，使用 UTF-8 和 `/` 分隔目录。SQL 分表版本使用 `"Shards": ["202601", "202602"]` 逐项替换 `{{shard}}`，后缀限 1 至 64 个英文字母、数字、下划线。追加分表时新增版本并只列新增后缀。
- SQLite 文件相对配置文件目录解析。应用可能按工作目录解析，建议使用同一绝对路径。仅允许普通文件，父目录事先创建。`Mode` 可省略或为 `ReadWrite`、`ReadOnly`。只读源不能部署。禁止 URI、内存库、密码和自定义 VFS。新库先在同目录临时文件完成部署，再移到目标位置，不覆盖已有文件。
- 各引擎使用对应的 SQL 方言。需要不同 SQL 时为数据源分别提供清单。SQL Server 不支持 `GO`，MySQL 不支持 `DELIMITER`。Oracle 每个脚本一条命令，匿名块从 `BEGIN` 或 `DECLARE` 开始，保留结尾分号，省略 SQL*Plus 的 `/`。

## 追加可空列与强类型种子

`samples/DatabaseDeployment/incremental.json` 是一份独立清单。`Models/Products.cs` 中的 `ProductV1` 映射 `products(id, label)`，`ProductV2` 保留原映射并追加 `[SugarColumn(ColumnName = "note", Length = 120, IsNullable = true)] public string? Note { get; set; }`。每次修订另建实体或种子类，保留旧类以供历史核验。

```json
[
  { "Version": 1, "CodeFirst": ["DeploymentModels.ProductV1"] },
  { "Version": 2, "Seed": { "Source": "DeploymentModels.ProductsV1" } },
  { "Version": 3, "AddColumns": ["DeploymentModels.ProductV2"] },
  { "Version": 4, "Seed": { "Source": "DeploymentModels.ProductsV2", "Mode": "Upsert", "UpdateColumns": ["note"] } },
  { "Version": 5, "Seed": { "Source": "DeploymentModels.ProductsV3", "Mode": "InsertOnly" } }
]
```

`Seed.Source` 指向同一 DLL 内的公开类，声明 `public static IReadOnlyList<T> Rows` 属性，`T` 必须是该表最近一次声明的实体。示例中第 4 版的数据如下。

```csharp
public static class ProductsV2
{
    public static IReadOnlyList<ProductV2> Rows =>
    [
        new() { Id = 1, Label = "ignored", Note = "updated" },
        new() { Id = 2, Label = "software", Note = "new" }
    ];
}
```

从仓库根目录在独立 SQLite 文件上分两次部署，首次执行 `--to 2` 后再预览升级。最后一次 `apply` 用于确认不会重放已登记的版本。

```powershell
dotnet build samples/DatabaseDeployment/Models -c Release -f net10.0
$model = 'samples/DatabaseDeployment/Models/bin/Release/net10.0/DeploymentModels.dll'
$config = 'samples/DatabaseDeployment/incremental.json'
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- apply --config $config --assembly $model --create --to 2
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config $config --assembly $model --json
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- apply --config $config --assembly $model --json
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- apply --config $config --assembly $model --json
```

第 2 版插入一行。第 3 版增加 `products.note`，旧行的值为 `NULL`。第 4 版只更新主键 1 的 `note`，完整插入主键 2 的行。第 5 版遇到已有主键 1，跳过整行。最终数据为 `(1, hardware, updated)`、`(2, software, new)`。在服务端使用相同的 `--manifest samples/DatabaseDeployment/incremental.json`，另用 `--config` 提供目标库配置，去掉 `--create`，按引擎要求确认非事务部署。

- `AddColumns` 只处理清单中已由 `CodeFirst` 声明的同名表。旧列的名称、类型、长度、可空性和映射属性必须保持一致，表属性也必须保留。每个实体至少增加一列，要求显式可空，不带主键、自增、默认值、索引、备注或自定义类型。工具只生成逐列的 `ALTER TABLE … ADD … NULL`。非空约束、改名、删列、修改类型和索引等操作请使用经审核的 `Script`。
- `AddColumns` 与 `Seed` 写入前都核对实际表的列集合、主键、可空性和兼容类型。加列完成后再次核对。手工改表或 SQL 变更可能使后续实体版本无法通过检查。该检查不能识别所有精度、排序规则、索引、默认值或约束差异。服务端在 `apply` 时检查实际结构。Oracle 从当前用户的 `USER_TAB_COLUMNS` 和约束视图读取原生类型、字符长度及主键。
- 普通标量支持 `string`、`short`、`int`、`long`、`decimal`、`bool` 和 `DateTime`。新增字符串需指定 1 至 2000 的长度，`decimal` 精度限 1 至 28，小数位数不能超过精度。新增 `Guid` 仅适用于 SQLite、PostgreSQL、KingbaseES 和 SQL Server。特殊类型、转换和驱动特有映射请使用 SQL。
- `Rows` 必须非空，提供完整行和显式主键，支持联合主键。禁止重复键、自增、序列和自定义列类型。缺失的主键行整行插入。已有行默认 `InsertOnly` 跳过。`Upsert` 必须明确列出允许更新的非主键**数据库列名**，大小写与映射一致。只在这些值有差异时执行更新，可空列的 `null` 表示写入 `NULL`。不会删除其他行。
- 所有命令读取清单时都会执行 `Rows` 和实体属性的取值代码，包括 `status`、`plan` 及目标版本以后的条目。让取值保持固定且无副作用，避免时间、随机数、外部服务和机密。种子逐行按主键查询并绑定参数，适用于少量基础数据。部署锁只协调部署工具，应用并发写入需要另行管控。

## 发布和故障恢复

1. 核对实际库和备份，优先在副本演练。接管已有表时用符合现状的 SQL 作为起始版本，工具不推断历史。所有脚本须由部署方审核。禁止手动提交、切库或改写迁移历史。服务端会保守拦截部分关键字，注释和字符串也可能触发，不能替代数据库权限隔离。
2. `--to` 指定清单内的目标版本，默认最新。`--timeout` 是等待部署锁的秒数，默认 5，范围 1 至 3600。SQLite 同时启用外键和脚本授权检查，禁止附加数据库、加载扩展、临时表、虚拟表以及除 `quick_check` 之外的 PRAGMA。触发器与视图定义中不能包含历史表保留名。
3. SQLite、PostgreSQL、KingbaseES、SQL Server 把可参与事务的操作与历史一同提交。失败时整批回滚。仅使用能参加当前事务的 DDL。序列、外部调用和其他事务外副作用需要单独处理。
4. [MySQL](https://dev.mysql.com/doc/refman/8.4/en/implicit-commit.html) 和 [Oracle](https://docs.oracle.com/en/database/oracle/oracle-database/19/sqlrf/Types-of-SQL-Statements.html) 的 DDL 可能隐式提交。`apply` 必须加 `--allow-non-transactional`。每版本先提交 `applied_utc IS NULL` 的记录，成功后填入时间。失败或中断可能已产生部分变更，后续命令遇到未完成记录返回 3。先停止其他写入并核对实际对象及数据，按备份流程恢复到部署前一致状态，再重试。禁止直接清空历史或盲目重放脚本。
5. `__zstack_migrations` 保存版本、来源、步骤名称、SHA-256 校验值和 UTC 时间。SQLite 旧版 SQL 校验值保持兼容。SQL 指纹覆盖版本、相对路径、后缀顺序和统一换行后的内容。原有 CodeFirst 指纹保持兼容，覆盖版本、驱动、下划线规则、类型名和映射。加列版本还记录操作类型，种子版本包含来源、策略、更新列及按声明顺序读取的所有行。校验失败时恢复当时的清单、脚本和模型。历史核验不能发现所有手工改表。禁止降级，已提交的修正使用新的前向版本。

## 自动化

`--json` 将报告写入标准输出，失败时把 `code` 和 `message` 写入标准错误。报告包含 `provider`、`planMode`、`transactionMode`、`currentVersion`、`targetVersion` 和 `steps`。步骤状态为 `applied`、`pending`、`deferred`、`listed`、`planned` 或 `executed`。`tables` 列出实体表，`addedColumns` 列出新增的 `表.列`，`seedMode` 显示种子策略。`changedRows` 统计种子实际插入或更新的行数，SQL 版本按驱动返回值统计，未执行或不适用时可能为空。避免在逻辑名称、表名和脚本路径中使用敏感信息。

| 退出码 | 含义 |
|---|---|
| 0 | 成功，包含无需升级 |
| 2 | 命令、配置、清单、程序集或显式确认无效 |
| 3 | 历史冲突、未完成记录、表名或表结构冲突、拒绝降级 |
| 4 | 获取部署锁失败 |
| 5 | SQL、驱动、文件或其他执行错误 |
| 130 | 已取消 |

## Windows 深目录

工具按进程架构定位自身 runtimes 目录中的 e_sqlite3.dll。原生库路径达到 248 字符后使用 Windows 扩展长度路径加载。验收脚本在 255 和 275 字符的安装场景执行只读 plan，检查目标版本及未创建数据库。此处理仅针对工具随附的 SQLite 原生库，不改变数据库文件、清单或第三方驱动的路径规则。
