# 试用项目模板

两个模板共用发号器和数据库的注册逻辑。共同的条件包引用在 [SharedPackages.xml](SharedPackages.xml) 维护，打包时写入各自项目。生成项目可以脱离仓库还原和构建。Web 应用和自带测试都调用 `OrdersApplication.CreateBuilder` 与 `Build`。测试使用独立配置、回环端口和内存存储，不连接部署用的 Redis、任务库或消息队列。测试节点号仅在测试项目提供，启用雪花 ID 时应用仍须配置唯一的 `Ids__WorkerId`。

| 命令 | 默认引用 | 生成结果 |
|---|---|---|
| `zstack-console` | `ZStack.Configuration`、Microsoft.Extensions.Hosting | 可直接运行的控制台项目 |
| `zstack-webapi` | `ZStack.AspNetCore` | 包含 `src` 和 `tests` 的解决方案 |
| `zstack-webapi --directory-config` | 两个 ZStack 运行库 | 在 Web 项目中加入订单默认值、选项绑定和启动校验 |

目标框架可选 `-f net10.0` 或 `-f net11.0`，默认 `net10.0`。使用 .NET 11 SDK 构建仓库。仅生成 .NET 10 应用时也可使用 .NET 10 SDK。

## 两个模板共用的配置与数据选项

| 选项 | 启用行为 |
|---|---|
| `--yaml` | 读取 `Configuration/defaults` 和当前环境目录下的 YAML/YML、INI、JSON。Web 同时打开目录配置 |
| `--options` | 用 ZStack.Options 和数据注解校验 Import 或 Orders，拒绝未知键。Web 自动打开目录配置 |
| `--json` | 控制台输出 Unix 毫秒示例。Web 为 MVC 与 Minimal API 注册同一规则，开发环境 GET /api/examples/time |
| `--query-cache` | 开启 SqlSugar 及 60 秒 WithCache 只读查询。默认 SQLite 与内存缓存，可组合 `--sqlsugar-provider` 和 `--cache redis` |
| `--snowflake` | 启动前必须分配独占的 `Ids__WorkerId`（0–1023）。组合 SqlSugar 时注册长整型主键委托。开发环境 POST /api/examples/id 返回十进制文本 |

```powershell
dotnet new zstack-console -n ImportJob --yaml --options --json --query-cache --snowflake
dotnet new zstack-webapi -n OrderApi --yaml --options --json --query-cache --snowflake
dotnet run --project ImportJob -- --Ids:WorkerId=7
dotnet run --project OrderApi/src -- --Ids:WorkerId=8 --environment=Development
```

也可以在各项目的 `Configuration/defaults/node.yaml` 写入 `Ids: { WorkerId: 7 }`，每个并行进程单独分配。不要在同一层重复 JSON 中已有的键。Redis 请按 CACHE.md 使用独立前缀，数据源、租户、环境或查询契约变化时更新缓存命名空间。示例查询只读，业务写入按 [SqlSugar 查询缓存](../docs/migration/SqlSugar.Caching.md) 处理失效。

## 选配 SqlSugar 和 EventBus

`zstack-console` 和 `zstack-webapi` 都可以单独选择数据库或消息功能，也可以组合使用。默认不引入相应的依赖、示例和文档。

| 选项 | 生成项目的行为 |
|---|---|
| `--sqlsugar` | 使用 SQLite 内存库做只读查询，无需准备数据库 |
| `--sqlsugar-provider` | 选择 `sqlite`、`postgresql`、`mysql`、`sqlserver`、`oracle` 或 `kingbase`，同时启用 SqlSugar |
| `--eventbus` | 提供 EasyNetQ 发布端和 `OrderSubmitted` 消费者。省略整个 `EventBus` 节时保持离线 |

```sh
dotnet new zstack-console -n Orders.Import --sqlsugar --eventbus
dotnet new zstack-webapi -n Orders.Api --sqlsugar --eventbus --scalar
dotnet new zstack-webapi -n Orders.Postgres --sqlsugar-provider postgresql
```

从本地包试用时，先按下方步骤安装和还原。服务器连接通过 `ConnectionStrings__Orders` 提供，示例只查询常量，不创建表或修改数据。使用 `--hangfire-storage` 时任务库使用独立的 `ConnectionStrings__Jobs`。数据库驱动、传递依赖和示例查询详见生成项目的 [SQLSUGAR.md](SqlSugar/SQLSUGAR.md)。

- Console 运行 `dotnet run --project Orders.Import` 可看到 `SqlSugar | provider=Sqlite value=1`。配置 RabbitMQ 后，追加 `-- --EventBusDemo:Publish=true` 发布一条消息并等待本实例消费。需要常驻时使用 `-- --EventBusDemo:Listen=true`。
- Web API 运行 `dotnet run --project Orders.Api/src -- --environment Development --urls http://127.0.0.1:5080`。开发环境的 `GET /api/examples/sqlsugar` 返回数据库类型和查询结果。`POST /api/examples/eventbus` 在未配置时返回 503，发布成功时返回 202 和订单 ID。其他环境不映射这两个示例路由。
- 消息连接、凭据、前缀与消费确认见 [EVENTBUS.md](EventBus/EVENTBUS.md)。不要在多个演示项目间复用队列前缀。只有明确请求发布才会发送演示消息。
- 生成的 Web 测试使用独立配置，SQLite 在内存执行，服务端驱动仅检查注册。测试不连接部署环境的数据库或 RabbitMQ。

## 选配业务异常与统一响应

Web API 模板默认直接返回订单。`--exceptions` 为订单不存在的情况指定业务码 10001，`--unify-result` 对订单控制器启用统一响应。可独立使用，也可一起使用。健康检查始终返回原始 JSON。

```sh
dotnet new zstack-webapi -n Orders.Api --exceptions --unify-result --scalar
dotnet test Orders.Api
dotnet run --project Orders.Api/src -- --environment Development --urls http://127.0.0.1:5080
```

访问 `/api/orders/1` 查看成功结果。访问 `/api/orders/2` 会收到 HTTP 404 和业务码 10001。生成目录中的 `RESULTS.md` 列出不同组合及错误消息的公开范围。

## 选配接口文档

仅 Web API 模板提供文档选项。`--openapi` 生成 JSON 文档，`--scalar` 同时提供 JSON 和交互界面。两者均未指定时不引入文档依赖。

```sh
dotnet new zstack-webapi -n Docs.Json --openapi
dotnet new zstack-webapi -n Docs.Interactive --scalar --directory-config
dotnet run --project Docs.Interactive/src -- --environment Development --urls http://127.0.0.1:5080
```

默认在开发环境访问 [OpenAPI JSON](http://127.0.0.1:5080/openapi/default.json) 和 [Scalar](http://127.0.0.1:5080/scalar/)。分组与授权见生成目录的 `OPENAPI.md`。

## 选配通用缓存

给任一模板添加 `--cache memory` 或 `--cache redis`，可同时启用 `--opentelemetry`。默认 `none` 不注册通用缓存。Redis 模式需通过 `Cache__Prefix` 和 `ConnectionStrings__Cache` 指定独立的命名空间与连接，选项与 Hangfire 存储相互独立。

```powershell
dotnet new zstack-console -n Cached.Import --cache memory
dotnet new zstack-webapi -n Cached.Orders --cache redis --opentelemetry
```

Console 批次示例记录缓存的生成时间。Web API 的 `GET /api/examples/cache` 返回生成时间，过期前重复请求应返回相同的值。详见 [CACHE.md](Caching/CACHE.md)。

## 选配轻推

给任一模板添加 `--qingtui` 即可引入对应版本的 `ZStack.QingTui` 核心包。默认关闭，可与目录配置和 Hangfire 选项组合。

```powershell
dotnet new zstack-console -n Messaging.Job --qingtui
dotnet new zstack-webapi -n Messaging.Api --qingtui
dotnet new zstack-webapi -n Messaging.Shared --qingtui --cache redis
```

未提供 `QingTuiClient` 配置节时，生成的项目可直接离线运行。按 [QINGTUI.md](QingTui/QINGTUI.md) 通过环境变量注入应用标识和密钥后，应用启动时会注册客户端，启动过程不会调用轻推接口。

组合 `--cache memory` 时自动使用宿主的内存缓存。组合 `--cache redis` 时还会引用 `ZStack.QingTui.Redis`，配置轻推应用时需通过 `QingTuiCache__Key` 提供共享加密密钥。组合 `--opentelemetry` 即可[追踪轻推调用](../docs/migration/QingTui.md#追踪轻推调用)。

## 选配 Serilog

在两个模板中加 `--serilog` 即可启用脱敏的结构化日志。默认使用文本控制台，配置文件、JSON 格式及日志级别见 [SERILOG.md](Serilog/SERILOG.md)。`--hangfire-serilog` 会复用通用日志管道并把当前任务的消息写到任务控制台。启用通用日志的项目可以独立选择是否启用 Hangfire 或 OpenTelemetry。

```powershell
dotnet new zstack-console -n Import.Worker --serilog
dotnet new zstack-webapi -n Orders.Api --serilog --opentelemetry
```

## 选配 OpenTelemetry

两个模板可加 `--opentelemetry`。Console 为导入批次记录跨度和计数。Web API 增加入站请求探针与 `/api/examples/telemetry` 示例，返回当前 Trace ID。可与 Hangfire 组合使用。未提供 `OTEL_EXPORTER_OTLP_ENDPOINT` 时无网络导出。

```powershell
dotnet new zstack-console -n Orders.Worker --opentelemetry
dotnet new zstack-webapi -n Orders.Api --opentelemetry --hangfire
```

服务名可由 `OTEL_SERVICE_NAME` 指定。配置方式见[遥测迁移说明](../docs/migration/OpenTelemetry.md)。上线前移除不需要的示例端点。

## 选配 Hangfire

两个模板默认均不引入 Hangfire。以下任一选项都会启用 Worker、五分钟心跳和任务进度条，只包含所选驱动。

| 选项 | 行为 |
|---|---|
| `--hangfire` | 默认使用内存存储，适合本地试运行 |
| `--hangfire-storage` | 选择 `memory`、`redis`、`postgresql` 或 `sqlserver` |
| `--hangfire-serilog` | 将任务内日志写入该次执行的控制台 |
| `--hangfire-dashboard` | 仅 Web API，映射只读 `/hangfire`。接入应用登录后，给查看者授予 `JobReader` 角色 |

安装下方模板包后，可直接生成以下项目。

```powershell
dotnet new zstack-console -n Jobs.Worker --hangfire --hangfire-serilog
dotnet new zstack-webapi -n Jobs.Api --hangfire-storage postgresql --hangfire-dashboard
```

持久化驱动从机密配置读取 `ConnectionStrings__Jobs`。关系库默认关闭自动建表。生成项目中的 [HANGFIRE.md](Hangfire/HANGFIRE.md) 说明了首次初始化、隔离前缀和 Schema 的设置。Console 运行 `dotnet run -- --Jobs:RunOnce=true` 可验证一次心跳。Web 项目测试使用独立内存存储。

## 1. 准备本地包

在仓库根目录打开新的 PowerShell 7 会话。若已有本次验证通过的 `artifacts/packages`，可跳过第一条命令。

```powershell
pwsh -NoProfile -File ./eng/verify.ps1
$feed = (Resolve-Path ./artifacts/packages).Path
$version = ([xml](Get-Content ./Directory.Build.props -Raw)).Project.PropertyGroup.Version
$external = (Get-Content ./src/ZStack.Configuration/obj/project.assets.json -Raw |
    ConvertFrom-Json -AsHashtable).project.restore.packagesPath
```

## 2. 在独立目录安装并生成

下列示例在系统临时目录中创建试用项目。要保留项目，可把 `$work` 设为仓库外的空目录。CLI 目录仅在本次 PowerShell 会话中生效，关闭会话即可恢复原设置。这样可以同时保留使用相同命令名的旧模板。

```powershell
$work = [IO.Directory]::CreateTempSubdirectory('ZStack-Preview-').FullName
Set-Location -LiteralPath $work
$env:DOTNET_CLI_HOME = Join-Path $work '.cli'
$env:DOTNET_NEW_HOME = Join-Path $work '.templates'
dotnet new install "$feed/ZStack.Framework.Templates.ConsoleApp.$version.nupkg" `
    "$feed/ZStack.Framework.Templates.WebApi.$version.nupkg"

dotnet new zstack-console -n ImportJob --no-update-check
dotnet new zstack-webapi -n Orders.Api --no-update-check
dotnet new zstack-webapi -n Configured.Api -f net11.0 --directory-config --no-update-check
```

本地版本 `11.0.0-preview.1` 尚未发布。`--no-update-check` 可避免 CLI 提示切回公共源的旧版模板。模板只生成文件，下一步显式还原依赖。

## 3. 还原、测试和运行

使用本次的本地源、独立缓存和构建仓库时已还原的外部依赖。重新打包相同版本后，请在新试用目录验证，避免复用旧缓存。

```powershell
foreach ($name in 'ImportJob', 'Orders.Api', 'Configured.Api') {
    dotnet restore $name --source $feed --packages "$work/cache" "-p:RestoreFallbackFolders=$external"
    if ($LASTEXITCODE) { throw "还原 $name 失败" }
}
dotnet run --project ImportJob --no-restore -- --Import:BatchSize=250
dotnet test Orders.Api --no-restore
dotnet test Configured.Api --no-restore
dotnet run --project Configured.Api/src --no-restore -- --urls http://127.0.0.1:5080 --Orders:DefaultStatus=ready
```

访问 [健康端点](http://127.0.0.1:5080/api/health) 应返回 `{"status":"ok"}`。[订单 1](http://127.0.0.1:5080/api/orders/1) 的状态为 `ready`。[订单 0](http://127.0.0.1:5080/api/orders/0) 返回 HTTP 400 和 `validation_failed`。按 Ctrl+C 停止服务。测试项目中的认证模拟和异常探针不会进入发布目录。

如果只拿到四个主包，可将 `$feed` 指向它们所在的目录并手动设置 `$version`。还原时用 `--source https://api.nuget.org/v3/index.json` 或组织内的外部依赖源替换 `"-p:RestoreFallbackFolders=$external"`，同时保留 `--source $feed` 和独立缓存。

## 4. 发布到本机目录

```powershell
dotnet publish ImportJob -c Release --no-restore -o ./out/console
dotnet publish Configured.Api/src -c Release --no-restore -o ./out/web
dotnet ./out/console/ImportJob.dll
dotnet ./out/web/Configured.Api.dll --urls http://127.0.0.1:5080
```

控制台与启用目录配置的 Web 应用均以程序所在目录为内容根。修改配置文件后重启生效。目录默认值只补齐已有配置源未提供的键。详见[目录配置规则](../src/ZStack.Configuration/README.md)。

## 维护模板

- [Template.props](Template.props) 在打包副本中写入运行库和第三方包版本。应用项目对 ZStack 使用精确版本，第三方版本取自 [Directory.Packages.props](../Directory.Packages.props)。
- 控制台入口及默认配置来自 [Console 示例](../samples/Console/Program.cs)。Web 项目按模板条件选择源码和文件。新增选项时同步检查启用与关闭后的依赖、文件和行为。
- [模板测试](../tests/ZStack.TemplateTests/TemplateTests.cs) 会从实际 NuGet 包生成项目，执行 Web 项目自带的测试，检查发布产物以及独立进程的 HTTP 和退出码。
