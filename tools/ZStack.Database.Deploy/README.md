# ZStack.Database.Deploy

`zstack-db` 面向 .NET 10 和 .NET 11。它按版本运行 SqlSugar CodeFirst 和 SQL，每次只处理一个 `ConfigId`。部署流程负责建表、分表、结构升级和种子。Web API 和 Console 启动不执行迁移。

## 选择数据库

| `DbType` | 目标 | `plan` | `apply` 的互斥和提交方式 |
|---|---|---|---|
| `Sqlite` | 普通文件 | 在内存副本执行并验证提交 | 先取得写锁，整批事务。新文件需要 `--create` |
| `PostgreSQL` | 已有库的 `public` 架构 | 只读核对版本 | 事务级 advisory lock，整批事务 |
| `SqlServer` | 已有库，使用默认架构为 `dbo` 的用户 | 只读核对版本 | 事务级 `sp_getapplock`，整批事务 |
| `MySql` | 已有库，使用 MySqlConnector | 只读核对版本 | `GET_LOCK` 会话锁，逐版本登记未完成状态 |
| `Oracle` | 当前用户的既有架构，需有 `DBMS_LOCK` 执行权限 | 只读核对版本 | `DBMS_LOCK.REQUEST` 会话锁，逐版本登记未完成状态。尚未实库验收 |

`status` 只检查历史和版本指纹。服务端 `plan` 的 `listed` 表示待执行，**不会执行 SQL、校验脚本语法或尝试建表**。在隔离副本演练后再部署。SQLite 的 `planned` 表示已在内存试跑，全库快照需足够内存。实际部署会在锁内重新检查历史，预览不保留锁。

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
dotnet tool install ZStack.Database.Deploy --tool-path ./artifacts/db-tools --version 0.0.0-local --source ./artifacts/packages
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

- 每版选择 `CodeFirst` 或 `Script`，版本号为严格递增的正整数，可以跳号。仅处理 `--source` 选定的配置，默认 `Main`。单项可省略 ID，多项必须显式命名，禁止仅大小写不同的重复名称。仅有租户库时直接指定其名称。
- `--assembly` 只接受显式提供的可信 DLL。加载程序集可能执行代码，`status` 和 `plan` 也需要信任该 DLL 和依赖。按完整类型名列出公开的非抽象、非泛型 `[SugarTable]` 实体，随程序集提供依赖。请使用兼容的 SqlSugar 版本和目标框架。不会扫描其他程序集。
- 使用 `SqlSugar.CodeFirst.InitTables` 在当前部署连接上创建新表。尊重 `SugarColumn`、`DbSettings.EnableUnderLine` 及 `SysTable` 优先于 `Tenant` 的归属规则。表名和列名限 1 至 63 个 ASCII 字母、数字、下划线，禁止数字开头及保留前缀 `__zstack_`、`sqlite_`。为跨库兼容，推荐显式小写名称。不同驱动的类型、默认值、索引和自增行为需实库验证。
- 一个表只声明一次。遇到已存在的目标表会拒绝自动同步。保留已部署版本的实体及其映射，例如 `CategoryV1`。添加列、重命名、修订种子等变更追加新的 SQL 版本。不要把会频繁变动的业务类直接当作历史快照。
- SQL 相对清单目录解析，使用 UTF-8 和 `/` 分隔目录。SQL 分表版本使用 `"Shards": ["202601", "202602"]` 逐项替换 `{{shard}}`，后缀限 1 至 64 个英文字母、数字、下划线。追加分表时新增版本并只列新增后缀。
- SQLite 文件相对配置文件目录解析。应用可能按工作目录解析，建议使用同一绝对路径。仅允许普通文件，父目录事先创建。`Mode` 可省略或为 `ReadWrite`、`ReadOnly`。只读源不能部署。禁止 URI、内存库、密码和自定义 VFS。新库先在同目录临时文件完成部署，再移到目标位置，不覆盖已有文件。
- 各引擎使用对应的 SQL 方言。需要不同 SQL 时为数据源分别提供清单。SQL Server 不支持 `GO`，MySQL 不支持 `DELIMITER`。Oracle 每个脚本一条命令，匿名块从 `BEGIN` 或 `DECLARE` 开始，保留结尾分号，省略 SQL*Plus 的 `/`。

## 发布和故障恢复

1. 核对实际库和备份，优先在副本演练。接管已有表时用符合现状的 SQL 作为起始版本，工具不推断历史。所有脚本须由部署方审核。禁止手动提交、切库或改写迁移历史。服务端会保守拦截部分关键字，注释和字符串也可能触发，不能替代数据库权限隔离。
2. `--to` 指定清单内的目标版本，默认最新。`--timeout` 是等待部署锁的秒数，默认 5，范围 1 至 3600。SQLite 同时启用外键和脚本授权检查，禁止附加数据库、加载扩展、临时表、虚拟表以及除 `quick_check` 之外的 PRAGMA。触发器与视图定义中不能包含历史表保留名。
3. SQLite、PostgreSQL、SQL Server 把可参与事务的操作与历史一同提交。失败时整批回滚。仅使用能参加当前事务的 DDL。序列、外部调用和其他事务外副作用需要单独处理。
4. [MySQL](https://dev.mysql.com/doc/refman/8.4/en/implicit-commit.html) 和 [Oracle](https://docs.oracle.com/en/database/oracle/oracle-database/19/sqlrf/Types-of-SQL-Statements.html) 的 DDL 可能隐式提交。`apply` 必须加 `--allow-non-transactional`。每版本先提交 `applied_utc IS NULL` 的记录，成功后填入时间。失败或中断可能已产生部分变更，后续命令遇到未完成记录返回 3。先停止其他写入并核对实际对象及数据，按备份流程恢复到部署前一致状态，再重试。禁止直接清空历史或盲目重放脚本。
5. `__zstack_migrations` 保存版本、来源、步骤名称、SHA-256 校验值和 UTC 时间。SQLite 旧版 SQL 校验值保持兼容。SQL 指纹覆盖版本、相对路径、后缀顺序和统一换行后的内容。CodeFirst 指纹覆盖版本、驱动、下划线规则、类型名和映射。校验失败时恢复当时的清单、脚本和模型。历史核验不能发现所有手工改表。禁止降级，已提交的修正使用新的前向版本。

## 自动化

`--json` 将报告写入标准输出，失败时把 `code` 和 `message` 写入标准错误。报告包含 `provider`、`planMode`、`transactionMode`、`currentVersion`、`targetVersion` 和 `steps`。步骤状态为 `applied`、`pending`、`deferred`、`listed`、`planned` 或 `executed`。`tables` 列出实体表，`changedRows` 按驱动返回的数据行数统计，可能为空。避免在逻辑名称、表名和脚本路径中使用敏感信息。

| 退出码 | 含义 |
|---|---|
| 0 | 成功，包含无需升级 |
| 2 | 命令、配置、清单、程序集或显式确认无效 |
| 3 | 历史冲突、未完成记录、表名冲突或拒绝降级 |
| 4 | 获取部署锁失败 |
| 5 | SQL、驱动、文件或其他执行错误 |
| 130 | 已取消 |
