# ZStack.Database.Deploy

`zstack-db` 用于部署 SQLite 文件库。它使用与 ZStack.SqlSugar 一致的 `DbConnection:ConnectionConfigs` 数据源名称，每次调用仅处理一个库。应用启动不需要加载本工具。

## 适用范围

应用使用 `ZStack.SqlSugar` 读写业务数据，发布流程使用 `zstack-db` 执行审核过的 SQL。工具不会扫描实体或在应用启动时自动同步表。运行库可以由应用选择驱动，部署工具目前仅实现 `DbType=Sqlite` 的文件库。

预览依赖 SQLite 的备份接口，已有库使用写事务串行升级，新库在同一目录创建并移入目标位置。这些操作需要按数据库分别实现和验证。仅替换驱动或更改 `DbType` 无法沿用这些保证。其他引擎请沿用其经过验证的迁移流程。

## 从本地包运行

在仓库根目录运行 `pwsh -NoProfile -File ./eng/verify.ps1` 后，使用 PowerShell 7 将工具安装到单独目录。示例仅在 `apply --create` 时创建 `samples/DatabaseDeployment/system.db` 或 `sales.db`。

```powershell
dotnet tool install ZStack.Database.Deploy --tool-path ./artifacts/db-tools --version 0.0.0-local --source ./artifacts/packages
$db = './artifacts/db-tools/zstack-db'
$config = 'samples/DatabaseDeployment/deploy.json'
& $db status --config $config
& $db plan --config $config --to 2
& $db apply --config $config --to 2 --create
& $db plan --config $config
& $db apply --config $config
& $db status --config $config --json
& $db plan --config $config --source Sales
& $db apply --config $config --source Sales --create
```

直接从源码运行预览可用 `dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config samples/DatabaseDeployment/deploy.json`。项目同时支持 .NET 10 和 .NET 11。

主库版本 1 和 2 创建订单及状态表并插入两条种子。版本 3 添加状态列与索引，版本 4 更新已有状态并加入发货状态。`Sales` 独立创建 `orders_202601` 与 `orders_202602` 并建索引。重复执行 `apply` 会跳过已有版本。不同数据库之间不共享事务。

## 编写清单

以下示例可独立使用。将配置保存为 `deploy.json`，在同一目录创建 `001.sql`。

```json
{
  "DbConnection": {
    "ConnectionConfigs": [
      { "DbType": "Sqlite", "ConnectionString": "Data Source=orders.db;Mode=ReadWrite" }
    ]
  },
  "DatabaseDeployment": {
    "Main": [
      { "Version": 1, "Script": "001.sql", "Shards": ["202601", "202602"] }
    ]
  }
}
```

```sql
CREATE TABLE orders_{{shard}} (id INTEGER PRIMARY KEY, amount_cents INTEGER NOT NULL);
```

- `--config` 指定含 `DbConnection` 的 JSON 文件。可把 `DatabaseDeployment` 放到另一个 JSON 根节点，通过 `--manifest` 指定。工具仅读取指定文件，不合并目录、环境变量、宿主默认值或机密。切勿提交真实凭证。
- 单库未指定 `ConfigId` 时取 `Main`。多库需要显式命名，名称不允许仅大小写不同。`--source` 默认为 `Main`，按大小写精确选择。仅有租户库时直接传该库名称。
- 数据库相对路径以配置文件目录为基准。应用运行时可能按工作目录解析，建议两端使用相同绝对路径。目标父目录需存在。`Mode` 可省略或指定 `ReadWrite`、`ReadOnly`。禁用内存库、URI、密码和自定义 VFS。只读连接只允许 `status` 和 `plan`。
- `Version` 必须为严格递增的正整数，可跳号。`Script` 是相对清单目录的 UTF-8 文件，目录用 `/` 分隔。一个文件可包含多条 SQL 和触发器。分表脚本使用 `{{shard}}`，按 `Shards` 顺序逐项替换，后缀限 1 至 64 个英文字母、数字或下划线。要增加分表，追加新版本并只列出新增后缀。
- 每个文件库保留一张 `__zstack_migrations`，记录版本、数据源、脚本路径、SHA-256 校验值与 UTC 时间。校验覆盖版本、相对路径、有序后缀和统一换行后的 SQL。清单必须保留全部历史，已发布的版本不能就地改写。修正种子时追加新的更新脚本。

## 部署和故障处理

1. 备份并验证可恢复性，核对实际目标路径。仅使用可信数据库、清单和审核过的 SQL，避免误删对象或业务数据。接管已有库前先在副本上核对结构和种子，编写匹配现状的首版脚本。工具不会推断已执行版本或自动生成结构差异。
2. `status` 仅读取历史。`plan` 把已有库复制到内存，或从空内存库开始，在副本执行选定版本并验证提交。预览需要容纳全库的内存，不保留快照或锁。实际数据、时间和锁竞争可能改变执行结果。
3. `apply` 在写事务内重新校验历史，一次提交本次所有待执行脚本及历史。任一步失败会回滚整批。新库须显式加 `--create`，先在同目录临时文件完成部署，再移到目标位置，不覆盖已有文件。该参数对已有库仍执行正常升级。
4. 工具自行控制事务，启用外键。脚本不可自行控制事务、附加数据库、直接操作历史表、加载扩展或使用临时表和虚拟表。仅允许只读的 `PRAGMA quick_check`。触发器和视图定义中禁止出现保留名称 `__zstack_migrations`。限制用于防误操作，不提供不可信 SQL 的安全沙箱。
5. `--to` 指定清单中已有的目标版本，默认最新。禁止降级。已提交变更通过追加修复版本或按备份流程恢复。校验失败时先找回原脚本和清单并核对数据源，勿清空历史。`--timeout` 控制等待锁的秒数，默认 5，范围 1 至 3600。它不限制脚本总耗时。

## 自动化

`--json` 将成功报告写入标准输出，失败时将 `code` 和 `message` 写入标准错误。报告中的 `currentVersion` 是目标库实际版本，`targetVersion` 是指定版本。`requiresCreation` 提示目标尚未创建。`steps` 区分 `applied`、`pending`、`deferred`、`planned` 和 `executed`。`changedRows` 为本次试跑或执行中 SQLite 计数的数据变动行数，含触发器影响，不计工具写入的历史。输出包含逻辑名称与相对脚本路径，请避免在名称中使用敏感信息。

| 退出码 | 含义 |
|---|---|
| 0 | 成功，包含无需升级 |
| 2 | 命令、配置、清单或建库选项无效 |
| 3 | 历史冲突或拒绝降级 |
| 4 | 锁等待超时 |
| 5 | SQL、文件或其他执行错误 |
| 130 | 已取消 |
