# ZStack.Framework

[从旧版迁移](docs/migration/README.md) · [模板参数](templates/README.md) · [API 检查与发布](eng/README.md)

面向 .NET 10 和 .NET 11 的独立扩展、项目模板和数据库部署工具。应用负责构建宿主、启用所需功能和安排中间件顺序。

| 运行库 | 入口 | 功能 |
|---|---|---|
| [ZStack.DependencyInjection](src/ZStack.DependencyInjection/README.md) | `services.AddZStackServices(typeof(OrderService).Assembly)` | 可选的显式程序集发现、注解注册和作用域执行 |
| [ZStack.Configuration](src/ZStack.Configuration/README.md) | `builder.AddZStackDirectoryDefaults()` | 按环境合并 JSON 和 INI，补齐宿主缺少的配置键 |
| [ZStack.Configuration.Yaml](src/ZStack.Configuration.Yaml/README.md) | `builder.AddZStackDirectoryDefaultsWithYaml()` | 允许 YAML、YML 与 JSON、INI 共用目录和冲突检查 |
| [ZStack.Options](src/ZStack.Options/README.md) | `services.AddZStackOptions<TOptions>()` | 严格绑定配置节，支持命名选项、数据注解与启动校验 |
| [ZStack.IO](src/ZStack.IO/README.md) | `await using var file = await TempFile.CreateTextAsync(text)` | 读写临时文本、行和字节，释放时清理 |
| [ZStack.Diagnostics](src/ZStack.Diagnostics/README.md) | `logger.MeasureAsync("report.orders", run)` | 记录实际耗时与执行结果，支持 ILogger 和 ActivitySource |
| [ZStack.AspNetCore](src/ZStack.AspNetCore/README.md) | `services.AddZStackProblemDetails()` | 处理未捕获异常和 MVC 模型验证失败，保留应用返回的状态码与正文 |
| [ZStack.Exceptions](src/ZStack.Exceptions/README.md) | `Oops.Business(10001, "订单不存在", 404)` | 将业务码、建议状态和公开提示分开，仅依赖 .NET 运行库 |
| [ZStack.AspNetCore.Exceptions](src/ZStack.AspNetCore.Exceptions/README.md) | `services.AddZStackExceptions()` | 将业务异常映射到 Problem Details，保留通用 500 处理 |
| [ZStack.AspNetCore.UnifyResult](src/ZStack.AspNetCore.UnifyResult/README.md) | `services.AddZStackUnifyResult()` | 为指定的控制器和 Minimal API 提供统一响应、分页附加数据和 OpenAPI 元数据 |
| [ZStack.AspNetCore.OpenApi](src/ZStack.AspNetCore.OpenApi/README.md) | `AddZStackOpenApi()`、`MapZStackOpenApi()` | 按分组生成 JSON 文档，默认仅开发环境可用 |
| [ZStack.AspNetCore.Scalar](src/ZStack.AspNetCore.Scalar/README.md) | `app.MapZStackScalar()` | 提供交互文档，沿用 OpenAPI 的分组、环境和授权策略 |
| [ZStack.Extensions](src/ZStack.Extensions/README.md) | `using ZStack.Extensions;` | 对象差异、日期和数值转换、查询参数、JSON 与集合工具，无额外包依赖 |
| [ZStack.Serialization.Json](src/ZStack.Serialization.Json/README.md) | `options.UseZStackJson(configure)` | 固定日期格式、Unix 秒和毫秒，支持 DateTime 与 DateTimeOffset |
| [ZStack.AspNetCore.Json](src/ZStack.AspNetCore.Json/README.md) | `services.AddZStackJson(configure)` | 在 MVC 和 Minimal API 共用时间约定，保留两套 JSON 选项 |
| [ZStack.Caching](src/ZStack.Caching/README.md) | `services.AddZStackMemoryCache(section)` | JSON 快照、过期策略、回源合并、内存缓存和键搜索 |
| [ZStack.Caching.Redis](src/ZStack.Caching.Redis/README.md) | `services.AddZStackRedisCache(connection, section)` | 独立前缀和连接，跨宿主共享、原子写入与续期、游标扫描 |
| [ZStack.Logging.Serilog](src/ZStack.Logging.Serilog/README.md) | `services.AddZStackSerilog(builder.Configuration)` | 结构化控制台与文件日志、敏感字段脱敏、追踪关联 |
| [ZStack.OpenTelemetry](src/ZStack.OpenTelemetry/README.md) | `services.AddZStackOpenTelemetry(builder.Configuration)` | 通用宿主的指标、追踪、采样与可选 OTLP 导出 |
| [ZStack.OpenTelemetry.AspNetCore](src/ZStack.OpenTelemetry.AspNetCore/README.md) | `.AddZStackAspNetCoreInstrumentation()` | Web 入站请求指标和追踪 |
| [ZStack.SqlSugar](src/ZStack.SqlSugar/README.md) | `services.AddZStackSqlSugar(section)` | 默认库和命名库、仓储、事务、分页、实体审计和慢 SQL 诊断 |
| [ZStack.SqlSugar.Caching](src/ZStack.SqlSugar.Caching/README.md) | `services.AddZStackSqlSugarQueryCache("orders-v1")` | 将 WithCache 查询接入通用内存缓存或 Redis，按数据源失效 |
| [ZStack.Hangfire](src/ZStack.Hangfire/README.md) | `services.AddZStackHangfire(factory, section)` | 立即、延迟和周期任务，按需启用执行服务器 |
| [ZStack.Hangfire.Redis](src/ZStack.Hangfire.Redis/README.md) | `services.AddZStackHangfireRedis(connection, section)` | Redis 任务存储、宿主专用连接与键前缀 |
| [ZStack.Hangfire.PostgreSql](src/ZStack.Hangfire.PostgreSql/README.md) | `services.AddZStackHangfirePostgreSql(connection, section)` | PostgreSQL 任务存储、独立 Schema 和按需建表 |
| [ZStack.Hangfire.SqlServer](src/ZStack.Hangfire.SqlServer/README.md) | `services.AddZStackHangfireSqlServer(connection, section)` | SQL Server 任务存储、独立 Schema 和按需建表 |
| [ZStack.Hangfire.Console](src/ZStack.Hangfire.Console/README.md) | `services.AddZStackHangfireConsole()` | 原生进度条、按任务作用域注入进度条工厂、在 Dashboard 查看进度 |
| [ZStack.Hangfire.Serilog](src/ZStack.Hangfire.Serilog/README.md) | `services.AddZStackHangfireSerilog()` 和 `log.WriteTo.ZStackHangfire(sp)` | 按本次任务执行记录 Serilog 日志 |
| [ZStack.Hangfire.AspNetCore](src/ZStack.Hangfire.AspNetCore/README.md) | `app.MapZStackHangfireDashboard(policy)` | 按应用授权策略映射管理界面，默认只读 |
| [ZStack.Messaging.EasyNetQ](src/ZStack.Messaging.EasyNetQ/README.md) | `services.AddZStackEasyNetQ(section)` | RabbitMQ 消息发布、显式订阅、作用域消费、重试和错误队列 |
| [ZStack.QingTui](src/ZStack.QingTui/README.md) | `services.AddZStackQingTui(section)` | 多应用凭据、身份、JS 签名、通讯录、媒体、消息、待办和流式文本 |
| [ZStack.QingTui.Redis](src/ZStack.QingTui.Redis/README.md) | `services.AddZStackQingTuiRedis(key)` | 复用 Redis 缓存连接，跨实例加密共享令牌和票据，协调刷新 |
| [ZStack.QingTui.AspNetCore](src/ZStack.QingTui.AspNetCore/README.md) | `app.MapZStackQingTuiMessages(...)` 和 `app.MapZStackQingTuiEvents(...)` | 用户消息验签、解密和智能助理事件接收、去重 |
| [ZStack.Ids](src/ZStack.Ids/README.md) | `services.AddZStackIds(workerId: 17)` | 独立雪花 ID 生成器，节点编号由部署方独占分配 |
| [ZStack.Ids.Redis](src/ZStack.Ids.Redis/README.md) | `services.AddZStackRedisIds(o => o.KeyPrefix = "orders:dev")` | 由宿主提供 Redis 连接，按租约分配并续期 WorkerId |

发号的 Redis 适配包依赖 `ZStack.Ids`，三种持久化任务存储、进度条与 Dashboard 各自依赖 `ZStack.Hangfire`，Serilog 适配包依赖 `ZStack.Hangfire.Console`。仅引用包不会注册服务、映射端点或加载配置。`11.0.0-preview.1` 仅供本地验证。

## 项目模板

| 模板 | 生成内容 | 选项 |
|---|---|---|
| [`zstack-console`](templates/ConsoleApp/README.md) | 通用宿主、目录配置、启动校验、日志和退出码 | `-f net10.0` 或 `-f net11.0` |
| [`zstack-webapi`](templates/WebApi/README.md) | 控制器、健康端点、Problem Details、可执行的 xUnit 测试 | 同上，加 `--directory-config` 启用目录配置，[`--openapi` 或 `--scalar`](templates/README.md#选配接口文档) 启用文档 |

两个模板默认生成 `net10.0` 项目。当前版本为本地预览，先按[模板使用说明](templates/README.md)安装本次打包的模板并指定本地还原源。

两个模板支持 [`--sqlsugar`、`--sqlsugar-provider` 和 `--eventbus`](templates/README.md#选配-sqlsugar-和-eventbus)。默认关闭，可单独使用或组合接入。未提供 RabbitMQ 配置时可用 SQLite 内存库离线运行。

通过 [`--cache memory` 或 `--cache redis`](templates/README.md#选配通用缓存) 选择通用缓存。默认不启用，独立于任务存储。

两个模板均可通过 `--hangfire` 启用内存 Worker、五分钟心跳和进度条。也可直接使用 `--hangfire-storage redis|postgresql|sqlserver`，按需追加 `--hangfire-serilog`。Web API 支持 `--hangfire-dashboard`，需对接登录和角色。详见[模板选项](templates/README.md#选配-hangfire)。

两个模板都可用 [`--qingtui`](templates/README.md#选配轻推) 引入轻推核心包，提供应用配置后才注册客户端。首次启动无需平台凭据。

```powershell
dotnet new zstack-console -n ImportJob --no-update-check
dotnet new zstack-webapi -n Orders.Api -f net11.0 --directory-config --no-update-check
```

两个模板都可用 [`--serilog`](templates/README.md#选配-serilog) 启用通用日志。`--hangfire-serilog` 同时接入任务控制台。

## 开发和验证

在仓库根目录使用 [global.json](global.json) 指定范围内的 .NET 11 SDK。双目标测试需要安装 .NET 和 ASP.NET Core 10、11 运行时。

```powershell
dotnet restore ZStack.Framework.slnx
dotnet build ZStack.Framework.slnx -c Release --no-restore
dotnet test ZStack.Framework.slnx -c Release --no-build
```

使用 PowerShell 7 运行与 CI 相同的检查。脚本先构建并打包，核对各目标的 DLL、PDB 和包说明。随后在独立缓存中还原本次生成的包，比较文件哈希，核对各示例、运行库与测试项目的包依赖，并发布和运行 SQLite 与 Hangfire 心跳示例。只有使用 Redis 适配的项目才会引入 Redis 客户端。最后针对这些包逐项目、逐目标运行测试，任一组未执行用例即报错。

模板测试会在临时目录安装本次打出的模板，在两个目标框架上生成控制台、最小 Web 和带目录配置的 Web 项目。测试覆盖还原、运行、发布和从其他工作目录启动。测试报告位于 `artifacts/results`。部署验证在隔离目录安装本次打包的工具，试跑主库升级、种子更新、重复执行、租户分表、实体建表、增量加列和强类型种子。验证通过后，运行库、符号包、两个模板包和部署工具包写入 `artifacts/packages`。脚本不会发布包。

```powershell
pwsh -NoProfile -File ./eng/verify.ps1
```

## 报表示例

[ReportDemo](samples/ReportDemo/Program.cs) 从 [YAML](samples/ReportDemo/Configuration/defaults/orders.yaml) 读取订单和行数上限，从 [INI](samples/ReportDemo/Configuration/defaults/format.ini) 读取格式。启动时校验 `Reports:Orders`，通过后写入并回读临时文件，释放文件并记录 `report.orders` 耗时。示例只读取程序目录下的配置和显式命令行参数。

```powershell
dotnet run --project samples/ReportDemo -f net10.0
dotnet run --project samples/ReportDemo -f net11.0 -- --environment=Development
dotnet run --project samples/ReportDemo -f net11.0 -- --environment=Development --Reports:Orders:Limit=1 --Reports:Orders:Format=tsv
```

依次输出 `format=csv rows=2`、`format=csv rows=3` 和 `format=tsv rows=1`。传入 `--Reports:Orders:Limit=0` 会在生成报表前以退出码 2 结束，不打印配置值。每个应用可独立选择 [YAML](docs/migration/Configuration.Yaml.md)、[选项绑定](docs/migration/Options.md)、[临时文件](docs/migration/IO.md) 和 [性能计时](docs/migration/Diagnostics.md)。

## 控制台示例

[Console](samples/Console/Program.cs) 将发布目录作为内容根目录，从 [import.json](samples/Console/Configuration/defaults/import.json) 读取批量大小。默认值为 100，命令行可覆盖。合法范围是 1 到 1000，超出范围时启动校验失败，退出码为 1。

```powershell
dotnet run --project samples/Console -f net10.0
dotnet run --project samples/Console -f net11.0 -- --Import:BatchSize=250
```

## Serilog 日志示例

```powershell
dotnet run --project samples/SerilogDemo -c Release -f net10.0
dotnet test tests/ZStack.Logging.Serilog.Tests -c Release
```

[示例](samples/SerilogDemo/Program.cs)输出两条共用 TraceId 和批次号的 JSON 日志。联系人与令牌应显示为 `[REDACTED]`，异常仅记录类型。通用日志独立于 Web、任务和遥测包。参见[配置与接入](src/ZStack.Logging.Serilog/README.md)和[迁移指南](docs/migration/Serilog.md)。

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

## 业务异常与统一响应示例

[Web API 模板](templates/README.md#选配业务异常与统一响应)支持独立使用 `--exceptions` 和 `--unify-result`。已有项目可参照[示例入口](samples/ApiResultsDemo/Program.cs)和[订单控制器](samples/ApiResultsDemo/OrdersController.cs)组合这些包。

```sh
dotnet run --project samples/ApiResultsDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080
```

在 [Scalar](http://127.0.0.1:5080/scalar/) 或 HTTP 客户端中比较以下 GET 请求。

| 路径 | HTTP 状态 | 返回内容 |
|---|---|---|
| `/api/health` | 200 | 直接返回 `{"status":"ok"}` |
| `/api/orders?page=1&pageSize=2` | 200 | `result` 包含两笔订单，`extras` 包含页码、页大小与总数 |
| `/api/orders?page=0` | 400 | 统一错误，省略无效输入与原始校验信息 |
| `/api/orders/999` | 404 | 统一错误，`code` 为 10001，`message` 为“订单不存在” |
| `/api/orders/raw/999` | 404 | 同一业务错误按 Problem Details 输出，公开提示在 `detail` |
| `/api/inventory/999` | 404 | Minimal API 的统一错误，`code` 为 20001 |

[业务异常迁移指南](docs/migration/Exceptions.md)说明旧 `Oops` 入口的公开范围。[统一响应迁移指南](docs/migration/UnifyResult.md)说明逐端点启用、具名提供器和跳过包装的方法。

## OpenAPI 与 Scalar 示例

```sh
dotnet run --project samples/OpenApiDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080
```

在 [Scalar](http://127.0.0.1:5080/scalar/) 切换“服务状态”和“订单查询”，用订单编号 `1` 试调。两份文档分别位于 [default.json](http://127.0.0.1:5080/openapi/default.json) 与 [orders.json](http://127.0.0.1:5080/openapi/orders.json)。只需 JSON 时，引用 OpenApi 包并省略 `MapZStackScalar()`。

非开发环境默认不映射文档。配置其他环境前请设置宿主认证和授权策略，详见 [OpenAPI 迁移说明](docs/migration/OpenApi.md) 与 [配置 Schema](schemas/openapi.schema.json)。

## Extensions 示例

```sh
dotnet run --project samples/ExtensionsDemo -f net11.0
```

[示例](samples/ExtensionsDemo/Program.cs) 先用 `before.Diff(after)` 预览状态变化，再显式回写。被忽略的主键不会被覆盖，内容相同的数组按 JSON 结构比较。旧代码的命名空间、时区与原生替代写法见 [Extensions 迁移说明](docs/migration/Extensions.md)。

## JSON 时间示例

独立使用时在自己的 `JsonSerializerOptions` 上调用 `UseZStackJson`。Web 应用引用 `ZStack.AspNetCore.Json` 即可配置 MVC 和 Minimal API，宿主之间互不影响。

```csharp
builder.Services.AddZStackJson(json => json.UnixTimeUnit = UnixTimeUnit.Milliseconds);
```

运行 [JsonDemo](samples/JsonDemo/Program.cs) 后，分别向 `/minimal` 和 `/mvc` 发送 `POST` 请求。指定 `Content-Type: application/json` 和正文 `{"id":7,"scheduledAt":"1250","deliveredAt":null}`，两处都返回数字 `1250`，代表 UTC 纪元后 1.25 秒。

```sh
dotnet run --project samples/JsonDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080
```

示例通过[文档转换器](samples/JsonDemo/TimeSchemaTransformer.cs)在 [OpenAPI](http://127.0.0.1:5080/openapi/default.json) 标注整数类型与单位。单独使用 JSON 包无需 OpenAPI。切换原来的日期格式、未指定时区和时间戳属性前，请核对[迁移说明](docs/migration/Serialization.Json.md)。

## 通用缓存示例与联调

应用显式选择一个后端，并注入 `IZStackCache`。读取结果包含命中标识、值和剩余时间。默认寿命 300 秒，可配置滑动过期。内存后端无需外部服务。

```csharp
var keys = await cache.SearchKeysAsync("product:*", limit: 50, cancellationToken: ct);
```

`*` 匹配任意长度，`?` 匹配一个 Unicode 标量。默认最多返回 100 个业务键，搜索不续期。配置 `Cache:Prefix=orders` 后，实际键名为 `orders:product:42`，搜索返回 `product:42`。升级时旧哈希键自然过期。

```powershell
dotnet run --project samples/CacheDemo -c Release -f net10.0
dotnet test tests/ZStack.Caching.Tests -c Release
```

使用本机专用 Redis 时，将 `ZSTACK_TEST_CACHE_REDIS_PORT` 设为该实例端口，再执行 `pwsh -NoProfile -File ./eng/verify.ps1`。实库测试使用回环地址、数据库 11 和独立键，覆盖跨宿主读写、前缀隔离、序列化、键搜索、滑动续期及绝对上限。可另设 `ZSTACK_TEST_CACHE_REDIS_CLUSTER_PORT` 指向本机专用集群的一个节点，验证跨主节点搜索。Redis 示例通过 `Cache__CacheType=Redis` 和 `ConnectionStrings__Cache` 选择后端与连接。

[迁移说明](docs/migration/Caching.md)列出旧版配置转换、切换和回退步骤。参见[配置 Schema](schemas/cache.schema.json)和[示例入口](samples/CacheDemo/Program.cs)。

## OpenTelemetry 示例与联调

两个模板均支持 [`--opentelemetry`](templates/README.md#选配-opentelemetry)。默认项目不引入遥测 SDK。已有项目在宿主中显式注册，连接接收端前可先运行[独立示例](samples/OpenTelemetryDemo/Program.cs)，预期输出 `OpenTelemetryDemo | spans=1 orders=1`。

```powershell
dotnet run --project samples/OpenTelemetryDemo -c Release -f net10.0 -- --OTEL_EXPORTER_OTLP_ENDPOINT=
dotnet test tests/ZStack.OpenTelemetry.Tests -c Release
```

[迁移指南](docs/migration/OpenTelemetry.md)说明服务标识、采样、接收基址与回退。[专项测试](tests/ZStack.OpenTelemetry.Tests)在本机动态端口检查 gRPC 和 HTTP/Protobuf 导出，验证请求到消息、任务和 SQL 的父子关系，以及轻推回调到出站请求的完整链路。默认在进程中模拟 AMQP 传输，按 [EventBus 联调](#eventbus-示例与联调)设置专用 RabbitMQ 变量后另跑真实代理用例。

## Hangfire 示例与联调

[HangfireDemo](samples/HangfireDemo/Program.cs) 默认使用内存存储登记五分钟心跳，立即触发一次，检查任务成功并从存储读回最终进度。运行后应看到 `HangfireDemo | zstack-template-heartbeat */5 * * * * | Succeeded` 和 `HangfireDemo | Heartbeat=100%`。

```powershell
dotnet run --project samples/HangfireDemo -c Release -f net10.0
dotnet test tests/ZStack.Hangfire.Tests -c Release
dotnet test tests/ZStack.Hangfire.AspNetCore.Tests -c Release
```

切换到 [SQL Server](src/ZStack.Hangfire.SqlServer/README.md) 时，通过机密配置提供 `ConnectionStrings__JobsSqlServer`，指定已创建的专用测试库。示例使用固定 Schema `zstack_heartbeat`，写入周期定义和执行历史。首次建表需要相应权限，之后可以直接复用。

```powershell
dotnet run --project samples/HangfireDemo -c Release -f net10.0 -- --JobStorage:Provider=SqlServer --JobStorage:PrepareSchemaIfNecessary=true
dotnet run --project samples/HangfireDemo -c Release -f net11.0 -- --JobStorage:Provider=SqlServer
```

`JobStorage` 是示例选择存储的配置。业务应用在注册时调用 `AddZStackHangfireSqlServer`，默认关闭自动建表。

[跨宿主测试](tests/ZStack.Hangfire.IntegrationTests/StorageTests.cs)只连接回环地址或本机专用 LocalDB 实例。按需设置以下环境变量，然后运行 `dotnet test tests/ZStack.Hangfire.IntegrationTests -c Release` 或 `pwsh -NoProfile -File ./eng/verify.ps1`。未指定实例时只执行离线检查。

| 存储 | 需要提供 | 隔离与写入范围 |
|---|---|---|
| Redis | `ZSTACK_TEST_HANGFIRE_REDIS_PORT` | 独立无密码测试实例，DB 13，随机键前缀 |
| PostgreSQL | `ZSTACK_TEST_HANGFIRE_POSTGRES_PORT`，另通过机密配置提供 `ZSTACK_TEST_HANGFIRE_POSTGRES_PASSWORD` | 库名和用户名都为 `zstack_test_hangfire`，用户须有创建 Schema 的权限，每次创建随机 Schema 和任务表 |
| SQL Server | `ZSTACK_TEST_HANGFIRE_SQLSERVER_PORT`，另通过机密配置提供 `ZSTACK_TEST_HANGFIRE_SQLSERVER_PASSWORD` | 仅连接 `127.0.0.1`，库名和登录名均为 `zstack_test_hangfire` |
| SQL Server LocalDB | `ZSTACK_TEST_HANGFIRE_SQLSERVER_LOCALDB` | Windows 集成认证，实例名以 `ZStackHangfire_` 开头，后接英文字母、数字或下划线，库名为 `zstack_test_hangfire` |

SQL Server 两种连接方式任选一种。请预先创建测试库，授予测试用户创建 Schema 和表的权限。每个用例在随机 Schema 中初始化任务表，再关闭自动建表重新连接。测试会写入任务、执行状态和周期定义。使用可弃用的专用实例，脚本不会清空 Redis 或删除数据库。业务接入见[配置说明](src/ZStack.Hangfire/README.md)、[进度条接入](src/ZStack.Hangfire.Console/README.md)、[Dashboard 授权](src/ZStack.Hangfire.AspNetCore/README.md)和[迁移指南](docs/migration/Hangfire.md)。

## EventBus 示例与联调

[EventBusDemo](samples/EventBusDemo/Program.cs) 用独立宿主注册一个消费者，启动订阅后发布一条消息，等待匹配的回执再退出。使用本机回环地址上的临时 RabbitMQ，预先准备专用虚拟主机 `zstack_test_bus` 和在该虚拟主机上具备配置、写入和读取权限的测试用户。通过机密配置提供 `ZSTACK_TEST_RABBITMQ_USER` 和 `ZSTACK_TEST_RABBITMQ_PASSWORD`。

```powershell
$env:ZSTACK_TEST_RABBITMQ_PORT = '5672'
dotnet run --project samples/EventBusDemo -c Release -f net10.0
dotnet test tests/ZStack.Messaging.EasyNetQ.Tests -c Release
pwsh -NoProfile -File ./eng/verify.ps1
```

示例输出 `EventBusDemo | published=1 received=1`。提供端口后，验收脚本会从当前 NuGet 包发布并运行示例，额外执行真实代理用例。测试使用随机前缀，示例使用固定前缀，均会在测试虚拟主机创建持久队列。未提供端口时默认测试与打包不需要 RabbitMQ。示例只使用随程序发布的 [JSON 配置](samples/EventBusDemo/appsettings.json) 和以上三个变量。

生产接入见[包说明](src/ZStack.Messaging.EasyNetQ/README.md)、[配置 Schema](schemas/eventbus.schema.json)及[旧版迁移说明](docs/migration/EventBus.md)。两个模板默认均不依赖 RabbitMQ。

## 轻推示例与联调

已注册 `AddZStackMemoryCache` 时，轻推自动使用宿主的内存缓存。已注册 `AddZStackRedisCache` 时，安装 `ZStack.QingTui.Redis` 并调用 `AddZStackQingTuiRedis(key)` 可共享加密凭据。模板可直接组合 `--qingtui --cache redis`，配置轻推应用时通过 `QingTuiCache__Key` 注入密钥。原独立前缀接法和切换步骤见[凭据缓存](docs/migration/QingTui.md#选择凭据缓存)。

运行[离线示例](samples/QingTuiDemo/Program.cs)可查看成员查询、OpenID 映射、模拟单人消息回执和 JS 签名。普通测试使用模拟响应和本机动态端口。完整验证会从打包结果发布并运行示例，检测到 Node.js 22 或更新版本时也会运行网页及智能助理的离线测试。

```powershell
dotnet run --project samples/QingTuiDemo -c Release -f net10.0
node --test samples/QingTuiWeb/qingtui-web.test.mjs samples/QingTuiAssistant/assistant.test.mjs
```

启用 `AddZStackOpenTelemetry` 后，宿主会自动[追踪轻推调用](docs/migration/QingTui.md#追踪轻推调用)。本机运行 `dotnet test tests/ZStack.OpenTelemetry.Tests -c Release --filter "FullyQualifiedName~QingTui|FullyQualifiedName~Collector_receives"` 可验证凭据续期、回调、发送和 OTLP 导出脱敏。

可选 Redis 联调只连接 `127.0.0.1` 的专用实例，使用数据库 12 与随机前缀。设置 `ZSTACK_TEST_QINGTUI_REDIS_PORT` 为该实例的端口后运行 `dotnet test tests/ZStack.QingTui.Redis.Tests -c Release` 或完整验证脚本。测试无需轻推账号。

参见[轻推迁移指南](docs/migration/QingTui.md)、[配置 Schema](schemas/qingtui.schema.json)、[通讯录迁移](docs/migration/QingTui.Directory.md)和[消息与待办](docs/migration/QingTui.Messages.md)。

## SqlSugar 示例

[SqlSugarDemo](samples/SqlSugarDemo/Program.cs) 只使用随示例发布的 [SQLite 内存库配置](samples/SqlSugarDemo/appsettings.json)，无需外部数据库或预建表。示例按订单 ID 排序，查询第 2 页，输出 `Main | page=2/2 total=3 order=3 status=shipped`。

```powershell
dotnet run --project samples/SqlSugarDemo -f net10.0
dotnet run --project samples/SqlSugarDemo -f net11.0
```

[配置 Schema](schemas/sqlsugar.schema.json) 描述运行时字段。[迁移说明](docs/migration/SqlSugar.md) 覆盖数据库驱动、租户路由、事务、缓存、发号、自动赋值与回退。每个库可单独开启对象写入规则和慢命令日志。两个项目模板默认均不引入 SqlSugar。

### SqlSugar 查询缓存

默认 `WithCache` 使用进程内缓存。选装 `ZStack.SqlSugar.Caching` 后，在已注册 SqlSugar 和通用缓存的宿主显式调用 `AddZStackSqlSugarQueryCache("orders-v1")`。未使用 `WithCache` 的查询继续直接访问数据库。使用事务时在成功提交后调用 `await db.InvalidateQueryCacheAsync(ct)`。共享 Redis 的应用请先核对[数据源、前缀与权限隔离](docs/migration/SqlSugar.Caching.md)。

[SqlSugarCacheDemo](samples/SqlSugarCacheDemo/Program.cs) 使用只读 SQLite 查询，并将通用缓存中的时间保存为 Unix 毫秒。三次查询分别演示首次读取、跨作用域命中和失效后重新读取，预期 `queries=3 commands=2 order=7`。

```powershell
dotnet run --project samples/SqlSugarCacheDemo -c Release -f net10.0
# 仅在已设置 ZSTACK_TEST_CACHE_REDIS_PORT 指向本机专用实例后运行
dotnet run --project samples/SqlSugarCacheDemo -c Release -f net11.0 -- --redis
```

## 数据库部署工具

[`zstack-db`](tools/ZStack.Database.Deploy/README.md) 由部署流程单独运行。提供 SQLite、PostgreSQL、KingbaseES（PG、Oracle、SQL Server 兼容模式）、SQL Server、MySQL 和 Oracle 适配器，读取 [`DbConnection`](schemas/sqlsugar.schema.json) 及 [`DatabaseDeployment`](schemas/database-deployment.schema.json)，每次按 `ConfigId` 选择一个库。应用启动不会执行迁移。

在仓库根目录预览[示例清单](samples/DatabaseDeployment/deploy.json)。这两条命令只在内存中试跑，不会创建示例库。

```powershell
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config samples/DatabaseDeployment/deploy.json
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config samples/DatabaseDeployment/deploy.json --source Sales
```

`status` 核对版本和脚本校验值。`apply` 提交待执行脚本，首次创建文件需要 `--create`。主库示例包含结构、种子和增量更新。`Sales` 示例按月份建表和索引。SQLite 在内存试跑，服务端数据库的 `plan` 只核对历史。MySQL 与 Oracle 需显式确认部分提交风险。完整命令和各库限制见[工具说明](tools/ZStack.Database.Deploy/README.md)。

[CodeFirst 示例](samples/DatabaseDeployment/codefirst.json)从[版本化实体](samples/DatabaseDeployment/Models/CategoryV1.cs)创建新表，再执行 SQL 种子和索引版本。只加载 `--assembly` 明确指定的可信程序集，[增量示例](samples/DatabaseDeployment/incremental.json)通过 `AddColumns` 为已登记的实体表追加可空列。`Seed` 默认只插入缺失行，`Upsert` 必须列出可更新列。其他结构变更继续使用新 SQL 版本。

```powershell
dotnet build samples/DatabaseDeployment/Models -c Release -f net10.0
$model = 'samples/DatabaseDeployment/Models/bin/Release/net10.0/DeploymentModels.dll'
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config samples/DatabaseDeployment/codefirst.json --assembly $model
dotnet run --project tools/ZStack.Database.Deploy -f net10.0 -- plan --config samples/DatabaseDeployment/incremental.json --assembly $model
```

## 实库验证

默认验证使用临时 SQLite 和固定 WorkerId。要验证 [Redis 租约](tests/ZStack.Ids.Tests)，可在运行 `eng/verify.ps1` 前设置 `ZSTACK_TEST_REDIS`，值为独立临时实例的回环 IP 和端口，例如 `127.0.0.1:16379`。测试会写入随机前缀的租约键并模拟失租。

服务端联调需要先构建 Release。每次、每个框架使用新的空测试库，名称以 `zstack_test_` 开头，Oracle 使用同前缀的测试用户。通过机密配置提供连接串。脚本会建表、写数据并注入冲突，MySQL 和 Oracle 会有意保留未完成记录。禁止连接业务库。

| 入口 | 需要的环境变量 | 验证内容 |
|---|---|---|
| [verify-server.ps1](eng/verify-server.ps1) | `ZSTACK_TEST_CONNECTION` | 单库分阶段部署、幂等与冲突处理 |
| [verify-runtime.ps1](eng/verify-runtime.ps1) | `ZSTACK_RUNTIME_MAIN`、`ZSTACK_RUNTIME_SALES` | 主库和租户库的路由、写入、精度、事务及分页。加 `-WithDeployment` 先在主库验证部署，再核对种子行 |

```powershell
pwsh -NoProfile -File ./eng/verify-runtime.ps1 -Provider PostgreSQL -Framework net10.0 -WithDeployment
```

`-Provider` 还可选 `Kdbndp`（金仓）、`SqlServer`、`MySql` 或 `Oracle`，`-Framework` 还可选 `net11.0`。联调报告位于 `artifacts/server-tests`。

金仓统一使用 `-Provider Kdbndp`。可加 `-KingbaseMode pg`、`oracle` 或 `sqlserver` 核对预期模式。脚本在写入前读取主库与租户库的 `database_mode`，两者必须一致。PG、Oracle 模式使用 `Search Path=public`。V9R4 SQL Server 模式的两条连接串均指定 `Search Path=dbo`。例如在准备好对应的两套空库连接后运行以下命令。

```powershell
pwsh -NoProfile -File ./eng/verify-runtime.ps1 -Provider Kdbndp -KingbaseMode sqlserver -Framework net11.0 -WithDeployment
```

## 设计和迁移

- [新一代架构设计方案](docs/architecture/新一代架构设计方案.md) 说明模块依赖、配置优先级和 HTTP 行为。
- [模块边界与迁移](docs/architecture/模块边界与迁移.md) 记录旧包去向、调用替换和回退条件。
- [原型验证与验收](docs/architecture/原型验证与验收.md) 列出各阶段验收要求。[旧版架构复盘](docs/review/架构复盘.md) 基于 `net10` 分支的 `9a794de`。

旧版依赖 `Inject()`、`UseZStackInject()` 或全局 `App` 的应用需要按迁移文档调整入口。

[MIT License](LICENSE) · [中文译文](LICENSE.zh)
