# ZStack.Framework

面向 .NET 10 和 .NET 11 的独立扩展、项目模板和数据库部署工具。应用负责构建宿主、启用所需功能和安排中间件顺序。

| 运行库 | 入口 | 功能 |
|---|---|---|
| [ZStack.Configuration](src/ZStack.Configuration/README.md) | `builder.AddZStackDirectoryDefaults()` | 按环境合并 JSON 和 INI，补齐宿主缺少的配置键 |
| [ZStack.AspNetCore](src/ZStack.AspNetCore/README.md) | `services.AddZStackProblemDetails()` | 处理未捕获异常和 MVC 模型验证失败，保留应用返回的状态码与正文 |
| [ZStack.SqlSugar](src/ZStack.SqlSugar/README.md) | `services.AddZStackSqlSugar(section)` | 默认库和命名库、仓储、事务、分页及命令诊断 |

三个包互不依赖。仅引用包不会注册服务、映射端点或加载配置。`0.0.0-local` 仅供本地验证。

## 项目模板

| 模板 | 生成内容 | 选项 |
|---|---|---|
| [`zstack-console`](templates/ConsoleApp/README.md) | 通用宿主、目录配置、启动校验、日志和退出码 | `-f net10.0` 或 `-f net11.0` |
| [`zstack-webapi`](templates/WebApi/README.md) | 控制器、健康端点、Problem Details、可执行的 xUnit 测试 | 同上，加 `--directory-config` 启用目录配置 |

两个模板默认生成 `net10.0` 项目。当前版本为本地预览，先按[模板使用说明](templates/README.md)安装本次打包的模板并指定本地还原源。

```powershell
dotnet new zstack-console -n ImportJob --no-update-check
dotnet new zstack-webapi -n Orders.Api -f net11.0 --directory-config --no-update-check
```

## 开发和验证

在仓库根目录使用 [global.json](global.json) 指定范围内的 .NET 11 SDK。双目标测试需要安装 .NET 和 ASP.NET Core 10、11 运行时。

```powershell
dotnet restore ZStack.Framework.slnx
dotnet build ZStack.Framework.slnx -c Release --no-restore
dotnet test ZStack.Framework.slnx -c Release --no-build
```

使用 PowerShell 7 运行与 CI 相同的检查。脚本先构建并打包，核对各目标的 DLL、PDB 和包说明。随后在独立缓存中还原本次生成的包，比较文件哈希，验证三个示例分别引用单个包、Web 测试组合引用两个包，并发布和运行 SQLite 示例。最后针对这些包逐项目、逐目标运行测试，任一组未执行用例即报错。

模板测试会在临时目录安装本次打出的模板，在两个目标框架上生成控制台、最小 Web 和带目录配置的 Web 项目。测试覆盖还原、运行、发布和从其他工作目录启动。测试报告位于 `artifacts/results`。部署验证在隔离目录安装本次打包的工具，试跑主库升级、种子更新、重复执行、租户分表及实体建表。验证通过后，三个运行库、符号包、两个模板包和部署工具包写入 `artifacts/packages`。脚本不会发布包。

```powershell
pwsh -NoProfile -File ./eng/verify.ps1
```

## 控制台示例

[Console](samples/Console/Program.cs) 将发布目录作为内容根目录，从 [import.json](samples/Console/Configuration/defaults/import.json) 读取批量大小。默认值为 100，命令行可覆盖。合法范围是 1 到 1000，超出范围时启动校验失败，退出码为 1。

```powershell
dotnet run --project samples/Console -f net10.0
dotnet run --project samples/Console -f net11.0 -- --Import:BatchSize=250
```

## Web API 示例

[WebApi](samples/WebApi/Program.cs) 仅引用 Web 包。运行示例后，在本机访问下列 GET 路径。

```powershell
dotnet run --project samples/WebApi -f net10.0 -- --urls http://127.0.0.1:5080
```

| 路径 | 预期结果 |
|---|---|
| `/api/health` | 200，`{"status":"ok"}` |
| `/api/orders/1` | 200，直接返回订单对象 |
| `/api/orders/0` | 400，Problem Details 的 `code` 为 `validation_failed` |
| `/api/orders/2` | 404，保留控制器的 NotFound 语义 |

启用异常处理需要同时注册服务和调用 `app.UseExceptionHandler()`。认证、授权、OpenAPI、缓存、日志后端等由宿主选择。测试中的模拟身份仅存在于测试项目中。

## SqlSugar 示例

[SqlSugarDemo](samples/SqlSugarDemo/Program.cs) 只使用随示例发布的 [SQLite 内存库配置](samples/SqlSugarDemo/appsettings.json)，无需外部数据库或预建表。示例按订单 ID 排序，查询第 2 页，输出 `Main | page=2/2 total=3 order=3 status=shipped`。

```powershell
dotnet run --project samples/SqlSugarDemo -f net10.0
dotnet run --project samples/SqlSugarDemo -f net11.0
```

[配置 Schema](schemas/sqlsugar.schema.json) 描述运行时字段。[迁移说明](docs/migration/SqlSugar.md) 覆盖数据库驱动、租户路由、事务、缓存与回退。两个项目模板默认均不引入 SqlSugar。

## 数据库部署工具

[`zstack-db`](tools/ZStack.Database.Deploy/README.md) 由部署流程单独运行。提供 SQLite、PostgreSQL、SQL Server、MySQL 和 Oracle 适配器，读取 [`DbConnection`](schemas/sqlsugar.schema.json) 及 [`DatabaseDeployment`](schemas/database-deployment.schema.json)，每次按 `ConfigId` 选择一个库。应用启动不会执行迁移。

在仓库根目录预览[示例清单](samples/DatabaseDeployment/deploy.json)。这两条命令只在内存中试跑，不会创建示例库。

```powershell
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config samples/DatabaseDeployment/deploy.json
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config samples/DatabaseDeployment/deploy.json --source Sales
```

`status` 核对版本和脚本校验值。`apply` 提交待执行脚本，首次创建文件需要 `--create`。主库示例包含结构、种子和增量更新。`Sales` 示例按月份建表和索引。SQLite 在内存试跑，服务端数据库的 `plan` 只核对历史。MySQL 与 Oracle 需显式确认部分提交风险。完整命令和各库限制见[工具说明](tools/ZStack.Database.Deploy/README.md)。

[CodeFirst 示例](samples/DatabaseDeployment/codefirst.json)从[版本化实体](samples/DatabaseDeployment/Models/CategoryV1.cs)创建新表，再执行 SQL 种子和索引版本。只加载 `--assembly` 明确指定的可信程序集，已有表的变更使用新 SQL 版本。

```powershell
dotnet build samples/DatabaseDeployment/Models -c Release -f net10.0
$model = 'samples/DatabaseDeployment/Models/bin/Release/net10.0/DeploymentModels.dll'
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config samples/DatabaseDeployment/codefirst.json --assembly $model
```

实库联调使用 `eng/verify-server.ps1`。先构建 Release 解决方案，通过 `ZSTACK_TEST_CONNECTION` 提供独立空测试库，再运行 `pwsh -NoProfile -File ./eng/verify-server.ps1 -Provider PostgreSQL -Framework net10.0`。也可选 `SqlServer`、`MySql` 或 `Oracle`。测试会写表并注入主键冲突，仅允许 `zstack_test_` 前缀的专用库或 Oracle 用户。MySQL 与 Oracle 测试会有意留下未完成记录，切勿连接业务库。

## 设计和迁移

- [新一代架构设计方案](docs/architecture/新一代架构设计方案.md) 说明模块依赖、配置优先级和 HTTP 行为。
- [模块边界与迁移](docs/architecture/模块边界与迁移.md) 记录旧包去向、调用替换和回退条件。
- [原型验证与验收](docs/architecture/原型验证与验收.md) 列出各阶段验收要求。[旧版架构复盘](docs/review/架构复盘.md) 基于 `net10` 分支的 `9a794de`。

消息、调度和轻推等集成仍在后续阶段。旧版依赖 `Inject()`、`UseZStackInject()` 或全局 `App` 的应用需要按迁移文档调整入口。

[MIT License](LICENSE) · [中文译文](LICENSE.zh)
