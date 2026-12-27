<div align="center">

# ZStack.Framework

面向 **.NET 10 / .NET 11** 的模块化开源扩展库、项目模板与数据库部署工具。

[![CI](https://github.com/zuozishi/ZStack.Framework/actions/workflows/ci.yml/badge.svg)](https://github.com/zuozishi/ZStack.Framework/actions/workflows/ci.yml)
![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4)
[![预览版 11.0.0-preview.1](https://img.shields.io/badge/version-11.0.0--preview.1-blue)](https://github.com/zuozishi/ZStack.Framework/releases/tag/v11.0.0-preview.1)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

[快速开始](#快速开始) · [模块总览](#模块总览) · [项目模板](#项目模板) · [数据库部署](#数据库部署工具) · [示例与联调](#示例与联调) · [从旧版迁移](docs/migration/README.md)

</div>

> [!NOTE]
> 首个预览版 [11.0.0-preview.1](https://github.com/zuozishi/ZStack.Framework/releases/tag/v11.0.0-preview.1) 已发布到 GitHub 和 [NuGet.org](https://www.nuget.org/packages?q=owner%3Awwb123123%20ZStack&prerel=true)，包含 **35 个运行库**、**2 个项目模板**和 **1 个数据库部署工具**。
> 稳定版 [10.10.0](https://github.com/zuozishi/ZStack.Framework/releases/tag/10.10.0) 由 [`net10` 分支](https://github.com/zuozishi/ZStack.Framework/tree/net10) 维护。使用 `Inject()`、`UseZStackInject()` 或全局 `App` 的项目升级前请阅读[迁移指南](docs/migration/README.md)。

## 核心特性

- **显式组合，没有隐式魔法**：不提供全局 `App` 静态容器或组件自动调度器；配置来源、服务注册与中间件顺序全部在 `Program.cs` 中直接可见。
- **按需引用，边界清晰**：35 个独立运行库（其中 17 个零内部依赖根包），仅引用包不会注册服务、映射端点或加载配置。
- **双目标原生支持**：统一面向 `net10.0` 与 `net11.0`，采用中央包管理（`Directory.Packages.props`），在 Windows 与 Linux 双平台执行构建、打包、消费者还原与 API 兼容性基线检查。
- **默认脱敏与最小暴露**：Options 绑定/校验错误、异常响应、Serilog、OpenTelemetry 与缓存遥测均避免泄露配置原值、连接串、密钥、参数、异常正文和缓存键。
- **运行时与部署分离**：`ZStack.SqlSugar` 在运行时不自动建库、建表或播种；结构变更、分表与种子更新统一交给独立的 [`zstack-db`](#数据库部署工具) 工具。
- **模板即起点**：`zstack-console` 与 `zstack-webapi` 默认仅引入最小依赖，按选项按需装配配置、文档、缓存、任务、消息、数据访问与可观测性模块。

## 快速开始

### 从 NuGet.org 安装

使用 .NET 10 或 .NET 11 SDK，在已有项目目录中按需添加运行库。新建项目可直接[安装项目模板](#项目模板)。

```powershell
# 控制台或 Worker 项目
dotnet package add ZStack.Configuration --version 11.0.0-preview.1

# ASP.NET Core 项目
dotnet package add ZStack.AspNetCore --version 11.0.0-preview.1
```

下方控制台示例还需要 `Microsoft.Extensions.Hosting`。普通控制台项目可运行 `dotnet package add Microsoft.Extensions.Hosting --version 10.0.16`，目标为 `net11.0` 时将版本改为 `11.0.1`。

### 最小代码体验

**控制台 / Worker**（使用 `ZStack.Configuration` 加载目录默认配置，完整示例见 [samples/Console](samples/Console/Program.cs)）：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZStack.Configuration;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.AddZStackDirectoryDefaults();
builder.Services.AddOptions<ImportOptions>()
    .BindConfiguration("Import")
    .Validate(o => o.BatchSize is > 0 and <= 1000, "Import:BatchSize 必须介于 1 和 1000 之间。")
    .ValidateOnStart();

using var host = builder.Build();
await host.StartAsync();
try
{
    var options = host.Services.GetRequiredService<IOptions<ImportOptions>>().Value;
    var log = host.Services.GetRequiredService<ILogger<Program>>();
    log.LogInformation("每批处理 {BatchSize} 条记录", options.BatchSize);
}
finally
{
    await host.StopAsync();
}

internal sealed class ImportOptions
{
    public int BatchSize { get; set; }
}
```

**Web API**（使用 `ZStack.AspNetCore` 提供 Problem Details，完整示例见 [samples/WebApi](samples/WebApi/Program.cs)）：

```csharp
using ZStack.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddZStackProblemDetails();

var app = builder.Build();
app.UseExceptionHandler();
app.UseRouting();
app.MapControllers();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
await app.RunAsync();
```

### 从仓库构建与试用

构建仓库需要 .NET 11 SDK（见 [global.json](global.json)）。双目标测试需要 .NET 和 ASP.NET Core 10、11 运行时，验证脚本需要 PowerShell 7。在仓库根目录运行以下命令。

```powershell
dotnet restore ZStack.Framework.slnx
dotnet build ZStack.Framework.slnx -c Release --no-restore
dotnet test ZStack.Framework.slnx -c Release --no-build
```

如需验证本地源码改动，运行 `pwsh -NoProfile -File ./eng/verify.ps1` 生成 `artifacts/packages`，再按[模板安装与本地源指南](templates/README.md)操作。

## 项目模板

从 NuGet.org 安装所需的模板。模板已指定本次预览版的运行库版本。

```powershell
dotnet new install ZStack.Framework.Templates.ConsoleApp@11.0.0-preview.1
dotnet new install ZStack.Framework.Templates.WebApi@11.0.0-preview.1
```

| 模板 | 默认生成内容 | 主要选项 |
|---|---|---|
| [`zstack-console`](templates/ConsoleApp/README.md) | 通用宿主、目录配置、启动校验、日志与退出码 | `-f net10.0\|net11.0` |
| [`zstack-webapi`](templates/WebApi/README.md) | 控制器、健康端点、Problem Details 与可执行的 xUnit 测试 | 同上，另有 `--directory-config`、`--openapi`、`--scalar`、`--exceptions`、`--unify-result`、`--hangfire-dashboard` |

两个模板默认生成 `net10.0` 项目，且默认不引入重型第三方依赖，可按需单独启用或自由组合：

| 类别 | 选项 |
|---|---|
| 配置、选项与 JSON | `--yaml`、`--options`、`--json`（Web 可加 `--directory-config`） |
| 文档与响应（仅 Web） | `--openapi`、`--scalar`、`--exceptions`、`--unify-result` |
| 数据访问与发号 | `--sqlsugar`、`--sqlsugar-provider sqlite\|postgresql\|mysql\|sqlserver\|oracle\|kingbase`、`--query-cache`、`--snowflake` |
| 缓存与消息 | `--cache memory\|redis`、`--eventbus` |
| 日志与可观测性 | `--serilog`、`--opentelemetry` |
| 后台任务 | `--hangfire`、`--hangfire-storage memory\|redis\|postgresql\|sqlserver`、`--hangfire-serilog`、`--hangfire-dashboard`（仅 Web） |
| 企业集成 | `--qingtui`（组合 `--cache redis` 时自动引用凭据共享包） |

```powershell
# 基础创建
dotnet new zstack-console -n ImportJob --no-update-check
dotnet new zstack-webapi -n Orders.Api -f net11.0 --directory-config --no-update-check

# 组合启用常见能力
dotnet new zstack-webapi -n Orders.Full --directory-config --scalar --exceptions --unify-result --serilog --opentelemetry --no-update-check
dotnet new zstack-console -n Orders.Worker --sqlsugar --eventbus --hangfire --hangfire-serilog --no-update-check
```

> [!TIP]
> 完整选项说明、配置键值、环境变量以及使用本地预览包还原/测试/发布的步骤见 [templates/README.md](templates/README.md)。未提供外部连接配置时，SqlSugar（SQLite 内存库）、轻推与 Hangfire（内存存储）均可离线启动。

## 模块总览

### 包依赖关系

> 箭头方向为依赖方向（扩展/适配包 → 被依赖的基础包）。

```mermaid
flowchart LR
    subgraph Web["Web 与序列化"]
        AspEx["ZStack.AspNetCore.Exceptions"] --> Asp["ZStack.AspNetCore"]
        AspEx --> Ex["ZStack.Exceptions"]
        Unify["ZStack.AspNetCore.UnifyResult"] --> Asp
        Scalar["ZStack.AspNetCore.Scalar"] --> OpenApi["ZStack.AspNetCore.OpenApi"]
        AspJson["ZStack.AspNetCore.Json"] --> Json["ZStack.Serialization.Json"]
    end

    subgraph ConfigAndObs["配置与可观测性"]
        Yaml["ZStack.Configuration.Yaml"] --> Cfg["ZStack.Configuration"]
        OtelAsp["ZStack.OpenTelemetry.AspNetCore"] --> Otel["ZStack.OpenTelemetry"]
    end

    subgraph DataAndCache["数据、缓存与发号"]
        SqlCache["ZStack.SqlSugar.Caching"] --> Sql["ZStack.SqlSugar"]
        SqlCache --> Cache["ZStack.Caching"]
        CacheRedis["ZStack.Caching.Redis"] --> Cache
        IdsRedis["ZStack.Ids.Redis"] --> Ids["ZStack.Ids"]
    end

    subgraph Jobs["后台任务"]
        HfRedis["ZStack.Hangfire.Redis"] --> Hf["ZStack.Hangfire"]
        HfPg["ZStack.Hangfire.PostgreSql"] --> Hf
        HfMs["ZStack.Hangfire.SqlServer"] --> Hf
        HfDash["ZStack.Hangfire.AspNetCore"] --> Hf
        HfSerilog["ZStack.Hangfire.Serilog"] --> HfConsole["ZStack.Hangfire.Console"]
        HfConsole --> Hf
    end

    subgraph Integration["轻推集成"]
        Qt["ZStack.QingTui"] --> Cache
        QtAsp["ZStack.QingTui.AspNetCore"] --> Qt
        QtRedis["ZStack.QingTui.Redis"] --> Qt
        QtRedis --> CacheRedis
    end

    subgraph Standalone["零内部依赖的独立包"]
        DI["ZStack.DependencyInjection"]
        Opt["ZStack.Options"]
        IO["ZStack.IO"]
        Diag["ZStack.Diagnostics"]
        Ext["ZStack.Extensions"]
        Serilog["ZStack.Logging.Serilog"]
        Bus["ZStack.Messaging.EasyNetQ"]
    end
```

### 基础与宿主

| 包 | 入口 API | 说明 |
|---|---|---|
| [ZStack.DependencyInjection](src/ZStack.DependencyInjection/README.md) | `services.AddZStackServices(typeof(OrderService).Assembly)` | 可选的显式程序集发现、注解注册和作用域执行 |
| [ZStack.Configuration](src/ZStack.Configuration/README.md) | `builder.AddZStackDirectoryDefaults()` | 按环境合并 JSON 和 INI，补齐宿主缺少的配置键 |
| [ZStack.Configuration.Yaml](src/ZStack.Configuration.Yaml/README.md) | `builder.AddZStackDirectoryDefaultsWithYaml()` | 允许 YAML、YML 与 JSON、INI 共用目录和冲突检查 |
| [ZStack.Options](src/ZStack.Options/README.md) | `services.AddZStackOptions<TOptions>()` | 严格绑定配置节，支持命名选项、数据注解与启动校验 |
| [ZStack.IO](src/ZStack.IO/README.md) | `await using var file = await TempFile.CreateTextAsync(text)` | 读写临时文本、行和字节，释放时清理 |
| [ZStack.Diagnostics](src/ZStack.Diagnostics/README.md) | `logger.MeasureAsync("report.orders", run)` | 通过 `TimeProvider` 记录耗时与结果，支持 `ILogger` 和 `ActivitySource` |
| [ZStack.Extensions](src/ZStack.Extensions/README.md) | `using ZStack.Extensions;` | 对象差异、日期和数值转换、查询参数、JSON 与集合工具，无额外包依赖 |

### Web、异常与 API 文档

| 包 | 入口 API | 说明 |
|---|---|---|
| [ZStack.AspNetCore](src/ZStack.AspNetCore/README.md) | `services.AddZStackProblemDetails()` | 处理未捕获异常和 MVC 模型验证失败，保留应用状态码与正文 |
| [ZStack.Exceptions](src/ZStack.Exceptions/README.md) | `Oops.Business(10001, "订单不存在", 404)` | 分离业务码、建议 HTTP 状态与公开提示，仅依赖 .NET 运行库 |
| [ZStack.AspNetCore.Exceptions](src/ZStack.AspNetCore.Exceptions/README.md) | `services.AddZStackExceptions()` | 将业务异常映射到 Problem Details，保留通用 500 处理 |
| [ZStack.AspNetCore.UnifyResult](src/ZStack.AspNetCore.UnifyResult/README.md) | `services.AddZStackUnifyResult()` | 为显式标记的控制器与 Minimal API 提供统一响应、分页附加数据和 OpenAPI 元数据 |
| [ZStack.AspNetCore.OpenApi](src/ZStack.AspNetCore.OpenApi/README.md) | `AddZStackOpenApi()`、`MapZStackOpenApi()` | 按分组生成 OpenAPI JSON 文档，默认仅开发环境可用 |
| [ZStack.AspNetCore.Scalar](src/ZStack.AspNetCore.Scalar/README.md) | `app.MapZStackScalar()` | 提供交互文档界面，沿用 OpenAPI 的分组、环境和授权策略 |

### JSON 序列化

| 包 | 入口 API | 说明 |
|---|---|---|
| [ZStack.Serialization.Json](src/ZStack.Serialization.Json/README.md) | `options.UseZStackJson(configure)` | 固定日期格式、Unix 秒与毫秒，支持 `DateTime` 与 `DateTimeOffset` |
| [ZStack.AspNetCore.Json](src/ZStack.AspNetCore.Json/README.md) | `services.AddZStackJson(configure)` | 在 MVC 和 Minimal API 共用时间约定，保留各自 JSON 选项 |

### 通用缓存

| 包 | 入口 API | 说明 |
|---|---|---|
| [ZStack.Caching](src/ZStack.Caching/README.md) | `services.AddZStackMemoryCache(section)` | JSON 快照、过期策略、回源合并、内存缓存和键搜索 |
| [ZStack.Caching.Redis](src/ZStack.Caching.Redis/README.md) | `services.AddZStackRedisCache(connection, section)` | 独立前缀和连接，跨宿主共享、原子写入与续期、游标扫描 |

### 日志与可观测性

| 包 | 入口 API | 说明 |
|---|---|---|
| [ZStack.Logging.Serilog](src/ZStack.Logging.Serilog/README.md) | `services.AddZStackSerilog(builder.Configuration)` | 结构化控制台与文件日志、敏感字段脱敏、追踪关联 |
| [ZStack.OpenTelemetry](src/ZStack.OpenTelemetry/README.md) | `services.AddZStackOpenTelemetry(builder.Configuration)` | 通用宿主的指标、追踪、采样与可选 OTLP 导出 |
| [ZStack.OpenTelemetry.AspNetCore](src/ZStack.OpenTelemetry.AspNetCore/README.md) | `.AddZStackAspNetCoreInstrumentation()` | Web 入站请求指标和追踪 |

### 数据访问与雪花发号

| 包 | 入口 API | 说明 |
|---|---|---|
| [ZStack.SqlSugar](src/ZStack.SqlSugar/README.md) | `services.AddZStackSqlSugar(section)` | 默认库和命名库、仓储、事务、分页、实体审计和慢 SQL 诊断 |
| [ZStack.SqlSugar.Caching](src/ZStack.SqlSugar.Caching/README.md) | `services.AddZStackSqlSugarQueryCache("orders-v1")` | 将 `WithCache` 查询接入通用内存缓存或 Redis，按数据源失效 |
| [ZStack.Ids](src/ZStack.Ids/README.md) | `services.AddZStackIds(workerId: 17)` | 独立雪花 ID 生成器，节点编号由部署方独占分配 |
| [ZStack.Ids.Redis](src/ZStack.Ids.Redis/README.md) | `services.AddZStackRedisIds(o => o.KeyPrefix = "orders:dev")` | 由宿主提供 Redis 连接，按租约分配并续期 WorkerId |

### 后台任务（Hangfire）

| 包 | 入口 API | 说明 |
|---|---|---|
| [ZStack.Hangfire](src/ZStack.Hangfire/README.md) | `services.AddZStackHangfire(factory, section)` | 立即、延迟和周期任务，按需启用执行服务器 |
| [ZStack.Hangfire.Redis](src/ZStack.Hangfire.Redis/README.md) | `services.AddZStackHangfireRedis(connection, section)` | Redis 任务存储、宿主专用连接与键前缀 |
| [ZStack.Hangfire.PostgreSql](src/ZStack.Hangfire.PostgreSql/README.md) | `services.AddZStackHangfirePostgreSql(connection, section)` | PostgreSQL 任务存储、独立 Schema 和按需建表 |
| [ZStack.Hangfire.SqlServer](src/ZStack.Hangfire.SqlServer/README.md) | `services.AddZStackHangfireSqlServer(connection, section)` | SQL Server 任务存储、独立 Schema 和按需建表 |
| [ZStack.Hangfire.Console](src/ZStack.Hangfire.Console/README.md) | `services.AddZStackHangfireConsole()` | 原生进度条、按任务作用域注入进度条工厂、在 Dashboard 查看进度 |
| [ZStack.Hangfire.Serilog](src/ZStack.Hangfire.Serilog/README.md) | `services.AddZStackHangfireSerilog()`、`log.WriteTo.ZStackHangfire(sp)` | 按本次任务执行记录 Serilog 日志 |
| [ZStack.Hangfire.AspNetCore](src/ZStack.Hangfire.AspNetCore/README.md) | `app.MapZStackHangfireDashboard(policy)` | 按应用授权策略映射管理界面，默认只读 |

### 消息总线与轻推集成

| 包 | 入口 API | 说明 |
|---|---|---|
| [ZStack.Messaging.EasyNetQ](src/ZStack.Messaging.EasyNetQ/README.md) | `services.AddZStackEasyNetQ(section)` | RabbitMQ 消息发布、显式订阅、作用域消费、重试和错误队列 |
| [ZStack.QingTui](src/ZStack.QingTui/README.md) | `services.AddZStackQingTui(section)` | 多应用凭据、身份、JS 签名、通讯录、媒体、消息、待办和流式文本 |
| [ZStack.QingTui.Redis](src/ZStack.QingTui.Redis/README.md) | `services.AddZStackQingTuiRedis(key)` | 复用 Redis 缓存连接，跨实例加密共享令牌和票据，协调刷新 |
| [ZStack.QingTui.AspNetCore](src/ZStack.QingTui.AspNetCore/README.md) | `app.MapZStackQingTuiMessages(...)`、`app.MapZStackQingTuiEvents(...)` | 用户消息验签、解密和智能助理事件接收、去重 |

## 数据库部署工具

从 [NuGet.org](https://www.nuget.org/packages/ZStack.Database.Deploy/11.0.0-preview.1) 安装后，可在任意项目中使用 `zstack-db`。

```powershell
dotnet tool install --global ZStack.Database.Deploy --version 11.0.0-preview.1
```

[`zstack-db`](tools/ZStack.Database.Deploy/README.md) 是独立的 .NET Tool，用于在部署阶段执行版本化 SQL、CodeFirst 建表、增量加列与种子更新。支持 `Sqlite`、`PostgreSQL`、`Kdbndp`（KingbaseES 的 PG、Oracle、SQL Server 兼容模式）、`SqlServer`、`MySql` 和 `Oracle`，每次按 `ConfigId` 操作一个数据源。

- `status`：核对历史记录与脚本校验值。
- `plan`：预览待执行版本（SQLite 在内存副本试跑；服务端数据库仅列出待执行版本，不试跑 SQL）。
- `apply`：加锁提交待执行版本，首次创建 SQLite 文件需要 `--create`。
- MySQL 与 Oracle 无 DDL 整批事务保证，需显式传入 `--allow-non-transactional` 并准备部分提交恢复方案。

```powershell
# 在仓库根目录预览示例清单（仅在内存中试跑，不会创建示例库）
zstack-db plan --config samples/DatabaseDeployment/deploy.json
zstack-db plan --config samples/DatabaseDeployment/deploy.json --source Sales

# 从可信实体程序集预览 CodeFirst 建表与增量加列（AddColumns / Seed / Upsert）
dotnet build samples/DatabaseDeployment/Models -c Release -f net10.0
$model = 'samples/DatabaseDeployment/Models/bin/Release/net10.0/DeploymentModels.dll'
zstack-db plan --config samples/DatabaseDeployment/codefirst.json --assembly $model
zstack-db plan --config samples/DatabaseDeployment/incremental.json --assembly $model
```

> `CodeFirst` 仅加载 `--assembly` 显式指定的可信程序集；`AddColumns` 仅为已登记表追加普通可空列；`Seed` 默认只插入缺失行，`Upsert` 必须显式列出可更新列。其他结构变更请通过新增 SQL 版本完成。完整参数和各库差异见 [tools/ZStack.Database.Deploy/README.md](tools/ZStack.Database.Deploy/README.md)。

## 配置 Schema

仓库在 `schemas/` 下提供 9 份 JSON Schema，可在编辑器中为配置文件启用校验与补全：

| 配置模块 | Schema 文件 |
|---|---|
| 通用缓存 | [cache.schema.json](schemas/cache.schema.json) |
| 数据库部署 | [database-deployment.schema.json](schemas/database-deployment.schema.json) |
| EventBus（EasyNetQ） | [eventbus.schema.json](schemas/eventbus.schema.json) |
| Hangfire | [hangfire.schema.json](schemas/hangfire.schema.json) |
| OpenAPI / Scalar | [openapi.schema.json](schemas/openapi.schema.json) |
| OpenTelemetry | [opentelemetry.schema.json](schemas/opentelemetry.schema.json) |
| 轻推客户端 | [qingtui.schema.json](schemas/qingtui.schema.json) |
| Serilog | [serilog.schema.json](schemas/serilog.schema.json) |
| SqlSugar | [sqlsugar.schema.json](schemas/sqlsugar.schema.json) |

## 仓库结构

```text
.
├── src/         # 35 个运行库（每个包附带独立 README.md）
├── tools/       # 独立数据库部署工具（ZStack.Database.Deploy / zstack-db）
├── templates/   # 2 个项目模板（zstack-console、zstack-webapi）与共享模板片段
├── samples/     # 18 个独立运行示例（覆盖控制台、Web、数据、缓存、任务、消息、轻推、遥测等）
├── tests/       # 29 个 xUnit v3 测试项目（含模板测试与可选实库联调）
├── schemas/     # 9 份配置文件 JSON Schema
├── eng/         # 构建验收、API 兼容性基线、发布清单核对与实库验证脚本
├── docs/        # 架构设计、模块边界、验收记录与旧版迁移指南
└── .github/     # Windows / Linux 双平台 CI 与 NuGet 可信发布工作流
```

## 示例与联调

以下示例默认均可离线运行（仅 `EventBusDemo` 需本机 RabbitMQ，可选 Redis/数据库联调需专用回环实例）：

| 示例 | 启动命令 | 覆盖模块 |
|---|---|---|
| [ReportDemo](samples/ReportDemo/Program.cs) | `dotnet run --project samples/ReportDemo -f net10.0` | YAML/INI、Options、TempFile、Diagnostics |
| [Console](samples/Console/Program.cs) | `dotnet run --project samples/Console -f net10.0` | 通用宿主、目录配置、启动校验 |
| [SerilogDemo](samples/SerilogDemo/Program.cs) | `dotnet run --project samples/SerilogDemo -c Release -f net10.0` | 结构化 JSON 日志、脱敏、TraceId |
| [WebApi](samples/WebApi/Program.cs) | `dotnet run --project samples/WebApi -f net10.0 -- --urls http://127.0.0.1:5080` | 控制器、健康端点、Problem Details |
| [ApiResultsDemo](samples/ApiResultsDemo/Program.cs) | `dotnet run --project samples/ApiResultsDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080` | 业务异常、统一响应、Minimal API |
| [OpenApiDemo](samples/OpenApiDemo/Program.cs) | `dotnet run --project samples/OpenApiDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080` | 分组 OpenAPI JSON 与 Scalar |
| [ExtensionsDemo](samples/ExtensionsDemo/Program.cs) | `dotnet run --project samples/ExtensionsDemo -f net11.0` | 对象差异预览与回写 |
| [JsonDemo](samples/JsonDemo/Program.cs) | `dotnet run --project samples/JsonDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080` | MVC 与 Minimal API 统一 JSON 时间 |
| [CacheDemo](samples/CacheDemo/Program.cs) | `dotnet run --project samples/CacheDemo -c Release -f net10.0` | 内存缓存与可选 Redis 联调 |
| [OpenTelemetryDemo](samples/OpenTelemetryDemo/Program.cs) | `dotnet run --project samples/OpenTelemetryDemo -c Release -f net10.0 -- --OTEL_EXPORTER_OTLP_ENDPOINT=` | 指标、追踪与 OTLP 导出 |
| [HangfireDemo](samples/HangfireDemo/Program.cs) | `dotnet run --project samples/HangfireDemo -c Release -f net10.0` | 内存/持久化存储、周期任务、进度条 |
| [QingTuiDemo](samples/QingTuiDemo/Program.cs) | `dotnet run --project samples/QingTuiDemo -c Release -f net10.0` | 轻推离线模拟、签名与消息 |
| [SqlSugarDemo](samples/SqlSugarDemo/Program.cs) | `dotnet run --project samples/SqlSugarDemo -f net10.0` | SQLite 内存库分页查询 |
| [SqlSugarCacheDemo](samples/SqlSugarCacheDemo/Program.cs) | `dotnet run --project samples/SqlSugarCacheDemo -c Release -f net10.0` | `WithCache` 查询缓存与失效 |

### 报表示例

[ReportDemo](samples/ReportDemo/Program.cs) 从 [YAML](samples/ReportDemo/Configuration/defaults/orders.yaml) 读取订单与行数上限，从 [INI](samples/ReportDemo/Configuration/defaults/format.ini) 读取格式，启动校验 `Reports:Orders` 后写入并回读临时文件，记录 `report.orders` 耗时。

```powershell
dotnet run --project samples/ReportDemo -f net10.0
dotnet run --project samples/ReportDemo -f net11.0 -- --environment=Development
dotnet run --project samples/ReportDemo -f net11.0 -- --environment=Development --Reports:Orders:Limit=1 --Reports:Orders:Format=tsv
```

依次输出 `format=csv rows=2`、`format=csv rows=3`、`format=tsv rows=1`；传入 `--Reports:Orders:Limit=0` 会在生成报表前以退出码 `2` 结束且不打印配置值。迁移说明见 [YAML](docs/migration/Configuration.Yaml.md)、[Options](docs/migration/Options.md)、[IO](docs/migration/IO.md) 与 [Diagnostics](docs/migration/Diagnostics.md)。

### 控制台示例

[Console](samples/Console/Program.cs) 以程序目录为内容根目录，从 [import.json](samples/Console/Configuration/defaults/import.json) 读取批量大小（默认 `100`，合法范围 `1–1000`，越界时启动校验失败并返回退出码 `1`）。

```powershell
dotnet run --project samples/Console -f net10.0
dotnet run --project samples/Console -f net11.0 -- --Import:BatchSize=250
```

### Serilog 日志示例

```powershell
dotnet run --project samples/SerilogDemo -c Release -f net10.0
dotnet test tests/ZStack.Logging.Serilog.Tests -c Release
```

[示例](samples/SerilogDemo/Program.cs)输出两条共用 `TraceId` 和批次号的 JSON 日志，联系人与令牌显示为 `[REDACTED]`，异常仅记录类型。详见[包说明](src/ZStack.Logging.Serilog/README.md)与[迁移指南](docs/migration/Serilog.md)。

### Web API 示例

```powershell
dotnet run --project samples/WebApi -f net10.0 -- --urls http://127.0.0.1:5080
```

| 路径 | 预期结果 |
|---|---|
| `/api/health` | `200`，`{"status":"ok"}` |
| `/api/orders/1` | `200`，直接返回订单对象 |
| `/api/orders/0` | `400`，Problem Details 的 `code` 为 `validation_failed` |
| `/api/orders/2` | `404`，保留控制器的 `NotFound` 语义 |

启用异常处理需同时注册 `AddZStackProblemDetails()` 并调用 `app.UseExceptionHandler()`。认证、授权、OpenAPI、缓存和日志后端由宿主自行选择。

### 业务异常与统一响应示例

[Web API 模板](templates/README.md#选配业务异常与统一响应)支持独立启用 `--exceptions` 和 `--unify-result`。运行 [ApiResultsDemo](samples/ApiResultsDemo/Program.cs) 后，可在 [Scalar](http://127.0.0.1:5080/scalar/) 或 HTTP 客户端对照原始响应与统一响应（控制器见 [OrdersController.cs](samples/ApiResultsDemo/OrdersController.cs)）：

```sh
dotnet run --project samples/ApiResultsDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080
```

| 路径 | HTTP 状态 | 返回内容 |
|---|---|---|
| `/api/health` | `200` | 直接返回 `{"status":"ok"}` |
| `/api/orders?page=1&pageSize=2` | `200` | `result` 含两笔订单，`extras` 含页码、页大小与总数 |
| `/api/orders?page=0` | `400` | 统一错误，省略无效输入与原始校验信息 |
| `/api/orders/999` | `404` | 统一错误，`code` 为 `10001`，`message` 为“订单不存在” |
| `/api/orders/raw/999` | `404` | 同一业务错误按 Problem Details 输出，公开提示在 `detail` |
| `/api/inventory/999` | `404` | Minimal API 的统一错误，`code` 为 `20001` |

详见[业务异常迁移指南](docs/migration/Exceptions.md)与[统一响应迁移指南](docs/migration/UnifyResult.md)。

### OpenAPI 与 Scalar 示例

```sh
dotnet run --project samples/OpenApiDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080
```

在 [Scalar](http://127.0.0.1:5080/scalar/) 切换“服务状态”和“订单查询”，用订单编号 `1` 试调；两份分组文档位于 [default.json](http://127.0.0.1:5080/openapi/default.json) 与 [orders.json](http://127.0.0.1:5080/openapi/orders.json)。只需 JSON 时仅引用 OpenApi 包并省略 `MapZStackScalar()`。非开发环境默认不映射文档，配置前请设置认证与授权策略，参见 [OpenAPI 迁移说明](docs/migration/OpenApi.md) 与 [openapi.schema.json](schemas/openapi.schema.json)。

### Extensions 示例

```sh
dotnet run --project samples/ExtensionsDemo -f net11.0
```

[示例](samples/ExtensionsDemo/Program.cs)先通过 `before.Diff(after)` 预览状态变化，再显式回写；被忽略的主键不会被覆盖，内容相同的数组按 JSON 结构比较。详见 [Extensions 迁移说明](docs/migration/Extensions.md)。

### JSON 时间示例

```csharp
builder.Services.AddZStackJson(json => json.UnixTimeUnit = UnixTimeUnit.Milliseconds);
```

独立使用时在自己的 `JsonSerializerOptions` 上调用 `UseZStackJson`。运行 [JsonDemo](samples/JsonDemo/Program.cs) 后，向 `/minimal` 和 `/mvc` 发送 `POST`（`Content-Type: application/json`，正文 `{"id":7,"scheduledAt":"1250","deliveredAt":null}`），两者均返回数字 `1250`。

```sh
dotnet run --project samples/JsonDemo -f net10.0 -- --environment Development --urls http://127.0.0.1:5080
```

示例通过[文档转换器](samples/JsonDemo/TimeSchemaTransformer.cs)在 [OpenAPI](http://127.0.0.1:5080/openapi/default.json) 标注整数类型与单位。切换日期格式、未指定时区或时间戳属性前请参阅[迁移说明](docs/migration/Serialization.Json.md)。

### 通用缓存示例与联调

应用显式选择一个后端并注入 `IZStackCache`（默认寿命 300 秒，支持滑动过期）。

```csharp
var keys = await cache.SearchKeysAsync("product:*", limit: 50, cancellationToken: ct);
```

`*` 匹配任意长度，`?` 匹配一个 Unicode 标量，默认最多返回 100 个业务键，搜索不续期。配置 `Cache:Prefix=orders` 后，实际键名为 `orders:product:42`，搜索返回 `product:42`。升级时旧哈希键自然过期。

```powershell
dotnet run --project samples/CacheDemo -c Release -f net10.0
dotnet test tests/ZStack.Caching.Tests -c Release
```

使用本机专用 Redis 时，将 `ZSTACK_TEST_CACHE_REDIS_PORT` 设为该实例端口，再执行 `pwsh -NoProfile -File ./eng/verify.ps1`。实库测试使用回环地址、数据库 `11` 和独立键，覆盖跨宿主读写、前缀隔离、序列化、键搜索、滑动续期及绝对上限；可另设 `ZSTACK_TEST_CACHE_REDIS_CLUSTER_PORT` 指向本机专用集群的一个节点验证跨主节点搜索。Redis 示例通过 `Cache__CacheType=Redis` 和 `ConnectionStrings__Cache` 选择后端与连接。详见[迁移说明](docs/migration/Caching.md)和 [cache.schema.json](schemas/cache.schema.json)。

### OpenTelemetry 示例与联调

两个模板均支持 [`--opentelemetry`](templates/README.md#选配-opentelemetry)，默认不引入遥测 SDK。运行[独立示例](samples/OpenTelemetryDemo/Program.cs)预期输出 `OpenTelemetryDemo | spans=1 orders=1`。

```powershell
dotnet run --project samples/OpenTelemetryDemo -c Release -f net10.0 -- --OTEL_EXPORTER_OTLP_ENDPOINT=
dotnet test tests/ZStack.OpenTelemetry.Tests -c Release
```

[专项测试](tests/ZStack.OpenTelemetry.Tests)在本机动态端口检查 gRPC 与 HTTP/Protobuf 导出，验证请求到消息、任务、SQL 的父子关系及轻推回调到出站请求的完整链路。默认模拟 AMQP 传输，按 [EventBus 联调](#eventbus-示例与联调)配置专用 RabbitMQ 变量后会另跑真实代理用例。详见[迁移指南](docs/migration/OpenTelemetry.md)。

### Hangfire 示例与联调

[HangfireDemo](samples/HangfireDemo/Program.cs) 默认使用内存存储登记五分钟心跳并立即触发一次，预期输出 `HangfireDemo | zstack-template-heartbeat */5 * * * * | Succeeded` 和 `HangfireDemo | Heartbeat=100%`。

```powershell
dotnet run --project samples/HangfireDemo -c Release -f net10.0
dotnet test tests/ZStack.Hangfire.Tests -c Release
dotnet test tests/ZStack.Hangfire.AspNetCore.Tests -c Release
```

切换到 [SQL Server](src/ZStack.Hangfire.SqlServer/README.md) 时，通过机密配置提供 `ConnectionStrings__JobsSqlServer`（示例使用固定 Schema `zstack_heartbeat`；业务应用调用 `AddZStackHangfireSqlServer` 时默认关闭自动建表）：

```powershell
dotnet run --project samples/HangfireDemo -c Release -f net10.0 -- --JobStorage:Provider=SqlServer --JobStorage:PrepareSchemaIfNecessary=true
dotnet run --project samples/HangfireDemo -c Release -f net11.0 -- --JobStorage:Provider=SqlServer
```

[跨宿主测试](tests/ZStack.Hangfire.IntegrationTests/StorageTests.cs)仅连接回环地址或本机专用 LocalDB 实例，未指定实例时仅执行离线检查：

| 存储 | 需要提供 | 隔离与写入范围 |
|---|---|---|
| Redis | `ZSTACK_TEST_HANGFIRE_REDIS_PORT` | 独立无密码测试实例，DB `13`，随机键前缀 |
| PostgreSQL | `ZSTACK_TEST_HANGFIRE_POSTGRES_PORT`、`ZSTACK_TEST_HANGFIRE_POSTGRES_PASSWORD`（机密配置） | 库名和用户名均为 `zstack_test_hangfire`，需创建 Schema 权限，每次创建随机 Schema 和任务表 |
| SQL Server | `ZSTACK_TEST_HANGFIRE_SQLSERVER_PORT`、`ZSTACK_TEST_HANGFIRE_SQLSERVER_PASSWORD`（机密配置） | 仅连接 `127.0.0.1`，库名和登录名均为 `zstack_test_hangfire` |
| SQL Server LocalDB | `ZSTACK_TEST_HANGFIRE_SQLSERVER_LOCALDB` | Windows 集成认证，实例名以 `ZStackHangfire_` 开头（后接字母/数字/下划线），库名为 `zstack_test_hangfire` |

SQL Server 两种方式任选其一，请预先创建测试库并授予创建 Schema 与表权限。脚本不会清空 Redis 或删除数据库，请使用可弃用的专用实例。详见 [Hangfire](src/ZStack.Hangfire/README.md)、[Console 进度条](src/ZStack.Hangfire.Console/README.md)、[Dashboard 授权](src/ZStack.Hangfire.AspNetCore/README.md)和[迁移指南](docs/migration/Hangfire.md)。

### EventBus 示例与联调

[EventBusDemo](samples/EventBusDemo/Program.cs) 使用本机回环 RabbitMQ 的专用虚拟主机 `zstack_test_bus`（测试用户需具备配置、写入与读取权限），通过机密配置提供 `ZSTACK_TEST_RABBITMQ_USER` 和 `ZSTACK_TEST_RABBITMQ_PASSWORD`：

```powershell
$env:ZSTACK_TEST_RABBITMQ_PORT = '5672'
dotnet run --project samples/EventBusDemo -c Release -f net10.0
dotnet test tests/ZStack.Messaging.EasyNetQ.Tests -c Release
pwsh -NoProfile -File ./eng/verify.ps1
```

示例输出 `EventBusDemo | published=1 received=1`。设置端口后，验收脚本会从当前包发布并运行示例并执行真实代理用例；测试使用随机前缀，示例使用固定前缀，均会创建持久队列。未设置端口时默认测试与打包无需 RabbitMQ。详见[包说明](src/ZStack.Messaging.EasyNetQ/README.md)、[eventbus.schema.json](schemas/eventbus.schema.json) 和[迁移说明](docs/migration/EventBus.md)。

### 轻推示例与联调

已注册 `AddZStackMemoryCache` 时轻推自动使用宿主内存缓存；已注册 `AddZStackRedisCache` 时，安装 `ZStack.QingTui.Redis` 并调用 `AddZStackQingTuiRedis(key)`（模板组合 `--qingtui --cache redis`，通过 `QingTuiCache__Key` 注入密钥）即可共享加密凭据。参见[凭据缓存](docs/migration/QingTui.md#选择凭据缓存)。

```powershell
# 离线示例（成员查询、OpenID 映射、模拟单人消息回执和 JS 签名）
dotnet run --project samples/QingTuiDemo -c Release -f net10.0
# Node.js 22+ 可运行网页与智能助理离线测试
node --test samples/QingTuiWeb/qingtui-web.test.mjs samples/QingTuiAssistant/assistant.test.mjs
# 验证凭据续期、回调、发送与 OTLP 导出脱敏
dotnet test tests/ZStack.OpenTelemetry.Tests -c Release --filter "FullyQualifiedName~QingTui|FullyQualifiedName~Collector_receives"
```

可选 Redis 联调仅连接 `127.0.0.1` 专用实例的数据库 `12`（随机前缀）：设置 `ZSTACK_TEST_QINGTUI_REDIS_PORT` 后运行 `dotnet test tests/ZStack.QingTui.Redis.Tests -c Release` 或完整验证脚本，测试无需轻推账号。详见[轻推迁移指南](docs/migration/QingTui.md)、[qingtui.schema.json](schemas/qingtui.schema.json)、[通讯录迁移](docs/migration/QingTui.Directory.md)和[消息与待办](docs/migration/QingTui.Messages.md)。

### SqlSugar 示例

[SqlSugarDemo](samples/SqlSugarDemo/Program.cs) 使用随示例发布的 [SQLite 内存库配置](samples/SqlSugarDemo/appsettings.json)，无需外部数据库，预期输出 `Main | page=2/2 total=3 order=3 status=shipped`。

```powershell
dotnet run --project samples/SqlSugarDemo -f net10.0
dotnet run --project samples/SqlSugarDemo -f net11.0
```

详见 [sqlsugar.schema.json](schemas/sqlsugar.schema.json) 和[迁移说明](docs/migration/SqlSugar.md)。

#### SqlSugar 查询缓存

默认 `WithCache` 使用进程内缓存。选装 `ZStack.SqlSugar.Caching` 后，在已注册 SqlSugar 和通用缓存的宿主显式调用 `AddZStackSqlSugarQueryCache("orders-v1")`；未使用 `WithCache` 的查询直接访问数据库；事务成功提交后调用 `await db.InvalidateQueryCacheAsync(ct)`。共享 Redis 前请核对[数据源、前缀与权限隔离](docs/migration/SqlSugar.Caching.md)。

```powershell
# 预期输出包含 queries=3 commands=2 order=7
dotnet run --project samples/SqlSugarCacheDemo -c Release -f net10.0
# 仅在已设置 ZSTACK_TEST_CACHE_REDIS_PORT 指向本机专用实例后运行
dotnet run --project samples/SqlSugarCacheDemo -c Release -f net11.0 -- --redis
```

## 开发、构建与验证

执行与 CI 一致的完整本地验收和 API 兼容性检查：

```powershell
pwsh -NoProfile -File ./eng/verify.ps1
pwsh -NoProfile -File ./eng/check-api.ps1
```

- `eng/verify.ps1` 构建并打包全部运行库、符号包、两个项目模板与 `zstack-db` 工具，在隔离缓存中还原并校验文件哈希与依赖边界，运行跨目标测试、示例、部署工具演练和模板生成测试；测试报告位于 `artifacts/results`，产物位于 `artifacts/packages`。脚本不会对外发布包。
- `eng/check-api.ps1` 通过 SDK `ApiCompat` 对比 [api-baseline.txt](eng/api-baseline.txt) 固定提交与当前候选包的公开 API、参数名与程序集版本。
- 版本规则、发布清单、校验与 NuGet 可信发布（OIDC）流程见 [eng/README.md](eng/README.md)。

## 实库验证

> [!WARNING]
> 实库联调仅允许连接可弃用的专用测试实例。脚本会建表、写入数据并注入冲突（MySQL 和 Oracle 会刻意保留未完成记录），**禁止连接业务库**。

- **Redis 节点租约**（[ZStack.Ids.Tests](tests/ZStack.Ids.Tests)）：运行 `eng/verify.ps1` 前设置 `ZSTACK_TEST_REDIS` 为独立临时实例的回环地址和端口（如 `127.0.0.1:16379`），测试会写入随机前缀租约键并模拟失租。
- **服务端数据库**：先构建 Release。每次、每个框架使用新的空测试库（名称以 `zstack_test_` 开头，Oracle 使用同前缀测试用户），通过机密配置提供连接串。

| 入口 | 需要的环境变量 | 验证内容 |
|---|---|---|
| [verify-server.ps1](eng/verify-server.ps1) | `ZSTACK_TEST_CONNECTION` | 单库分阶段部署、幂等与冲突处理 |
| [verify-runtime.ps1](eng/verify-runtime.ps1) | `ZSTACK_RUNTIME_MAIN`、`ZSTACK_RUNTIME_SALES` | 主库和租户库的路由、写入、精度、事务及分页；加 `-WithDeployment` 先验证主库部署并核对种子行 |

```powershell
pwsh -NoProfile -File ./eng/verify-runtime.ps1 -Provider PostgreSQL -Framework net10.0 -WithDeployment
```

`-Provider` 支持 `PostgreSQL`、`Kdbndp`（金仓）、`SqlServer`、`MySql`、`Oracle`；`-Framework` 支持 `net10.0`、`net11.0`；联调报告输出到 `artifacts/server-tests`。金仓可加 `-KingbaseMode pg|oracle|sqlserver` 核对主库与租户库的 `database_mode`（PG / Oracle 模式使用 `Search Path=public`，V9R4 SQL Server 模式两条连接串均指定 `Search Path=dbo`）：

```powershell
pwsh -NoProfile -File ./eng/verify-runtime.ps1 -Provider Kdbndp -KingbaseMode sqlserver -Framework net11.0 -WithDeployment
```

## 文档与迁移

- [新一代架构设计方案](docs/architecture/新一代架构设计方案.md) — 模块依赖、配置优先级、取舍依据与 HTTP 行为
- [模块边界与迁移](docs/architecture/模块边界与迁移.md) — 旧包去向、API 替换与回退条件
- [迁移指南总览](docs/migration/README.md) — 从旧版 `net10` 分支迁往新一代开发线的分步指南
- [原型验证与验收](docs/architecture/原型验证与验收.md) — 各阶段验收要求与验证结论
- [旧版架构复盘](docs/review/架构复盘.md) — 基于 `net10` 分支 `9a794de` 的历史复盘记录
- [模板说明](templates/README.md) · [API 检查与发布](eng/README.md)

## 参与贡献

欢迎通过 [Issues](https://github.com/zuozishi/ZStack.Framework/issues) 反馈问题或提交 Pull Request。提交前请确认：

- 新增或修改行为包含对应 xUnit v3 测试，并保持宿主与作用域相互独立；
- 在根目录通过 `dotnet build`、`dotnet test`、`eng/verify.ps1` 与 `eng/check-api.ps1`；
- 测试不依赖企业环境、业务库或非回环测试实例；
- Git 提交消息使用简体中文并遵循约定式提交规范（Conventional Commits）。

## 许可证

本项目基于 [MIT License](LICENSE) 开源，附[中文译文](LICENSE.zh)仅供参考。
