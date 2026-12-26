# ZStack.Framework 开发指南

当前开发线为新一代框架，解决方案位于仓库根目录。旧版 `framework/` 的组件系统与发布脚本不适用于本开发线。

## 结构

- `src/ZStack.DependencyInjection` 只检查显式传入的程序集。新增注册策略应测试冲突、重复调用与异步作用域释放。
- `src/ZStack.Configuration` 提供 JSON 和 INI 目录默认值。`src/ZStack.Configuration.Yaml` 按需扩展格式，沿用同一套目录、冲突和优先级规则。基础包不引入 YAML 解析器。
- `src/ZStack.Options` 显式注册配置节和命名选项。保持原生 Options 生命周期，绑定和校验错误不得输出配置原值。
- `src/ZStack.IO` 只在可信目录创建并清理自己持有的临时文件。`src/ZStack.Diagnostics` 通过 TimeProvider 计时，使用固定操作名，禁止记录参数、返回值和异常正文。用 [ReportDemo](samples/ReportDemo/Program.cs) 验证四个模块的组合行为。
- `src/ZStack.AspNetCore` 提供可选的 Problem Details 处理，应用自行组织路由和授权。
- `src/ZStack.Exceptions` 提供独立的业务异常，`src/ZStack.AspNetCore.Exceptions` 将明确公开的 4xx 提示交给 Web 错误处理器。内部异常、上游消息和校验原值不得写入响应。
- `src/ZStack.AspNetCore.UnifyResult` 仅包装显式标记的端点。保持 HTTP 状态、响应头和 OpenAPI 模型一致。用 `samples/ApiResultsDemo` 对照原始响应和统一响应。Web API 模板可分别启用 `--exceptions` 和 `--unify-result`。
- `src/ZStack.AspNetCore.OpenApi` 生成分组 JSON，`src/ZStack.AspNetCore.Scalar` 单独提供界面。两个入口共用配置、环境与策略。Web API 模板通过 `--openapi` 或 `--scalar` 选择，默认关闭。
- `src/ZStack.Extensions` 只依赖 .NET 运行库。工具方法使用显式命名空间，保持时间单位、时区和转换失败行为可验证。
- `src/ZStack.Serialization.Json` 为每份 JSON 选项配置时间格式或 Unix 单位。`src/ZStack.AspNetCore.Json` 同时接入 MVC 和 Minimal API。更改时间契约须核对 [JsonDemo](samples/JsonDemo/Program.cs) 的文档映射、请求和响应。
- `src/ZStack.Caching` 提供 JSON 通用缓存与独立内存后端，`src/ZStack.Caching.Redis` 提供可选共享后端。仅使用本机专用实例进行 [Redis 联调](README.md#通用缓存示例与联调)。缓存诊断使用 ActivitySource 和 Meter，禁止把键、值、前缀和连接写入遥测。
- `src/ZStack.SqlSugar` 提供按作用域隔离的数据访问。示例和测试显式引用 SQLite 驱动，运行时不执行结构或种子变更。实体赋值和慢 SQL 按数据源启用。
- `src/ZStack.SqlSugar.Caching` 将显式的 `WithCache` 查询接到通用缓存。反射仍用本地缓存，事务中绕过查询缓存。修改失效逻辑时验证慢查询回填、跨宿主与多数据源隔离。使用 `ZSTACK_TEST_CACHE_REDIS_PORT` 连接本机专用 Redis。
- `src/ZStack.Logging.Serilog` 由宿主显式选择，支持文本和 JSON 输出。标准示例与 [Schema](schemas/serilog.schema.json) 一起验证。仅将脱敏后的事件转发给任务控制台等接收器，避免修改静态 `Log.Logger`。
- `src/ZStack.OpenTelemetry` 负责运行时与 HTTP 客户端指标、追踪和可选 OTLP 导出，`src/ZStack.OpenTelemetry.AspNetCore` 单独提供入站探针。联调使用本机接收端。业务包只用 ActivitySource 和 Meter，不依赖遥测 SDK。参见 [OpenTelemetry](README.md#opentelemetry-示例与联调)。
- `src/ZStack.Hangfire` 负责调度、显式周期登记和可选执行服务器。存储由宿主选择。`src/ZStack.Hangfire.Console` 提供可选的原生进度条和作用域工厂。`src/ZStack.Hangfire.AspNetCore` 单独提供带授权的 Dashboard。`src/ZStack.Hangfire.Redis`、`src/ZStack.Hangfire.PostgreSql` 和 `src/ZStack.Hangfire.SqlServer` 分别提供持久化存储，`src/ZStack.Hangfire.Serilog` 将任务日志写入当前执行的控制台。两个模板默认关闭 Hangfire。离线使用内存存储，Redis、PostgreSQL 和 SQL Server 联调仅连接本机专用测试实例，参见 [Hangfire 联调](README.md#hangfire-示例与联调)。
- `src/ZStack.Messaging.EasyNetQ` 提供 RabbitMQ 连接和显式订阅。普通测试离线运行。配置 `ZSTACK_TEST_RABBITMQ_PORT` 后仅在本机专用虚拟主机 `zstack_test_bus` 测试，参见 [EventBus 联调](README.md#eventbus-示例与联调)。
- `src/ZStack.QingTui` 提供轻推客户端，`ZStack.QingTui.Redis` 和 `ZStack.QingTui.AspNetCore` 分别提供共享凭据与回调端点。示例和测试不调用企业环境。设置 `ZSTACK_TEST_QINGTUI_REDIS_PORT` 后仅连接本机专用 Redis，参见[轻推联调](README.md#轻推示例与联调)。
- `src/ZStack.Ids` 提供独立雪花发号，`src/ZStack.Ids.Redis` 提供可选的 WorkerId 租约。SqlSugar 只通过宿主提供的委托获取长整型主键。
- `tools/ZStack.Database.Deploy` 打包为独立的 `zstack-db` 工具。`status` 和 `plan` 仅读取目标库，`apply` 显式迁移一个数据源。SQLite 试跑内存副本，服务端仅列出待执行版本。CodeFirst 使用可信 DLL 和显式类型创建新表，`AddColumns` 仅为已登记表追加普通可空列，`Seed` 支持按主键插入和指定列更新。其他结构变更走新 SQL 版本。验证部署变更使用临时数据库，已执行的脚本保持原样并通过新增版本升级。
- `samples` 展示各个包的独立用法。`tests` 使用 xUnit v3，Web 测试仅监听本机动态端口。
- `templates` 提供 `zstack-console` 和 `zstack-webapi`。模板打包项目引用 `Template.props`，由它向打包副本写入版本。Console 的入口和配置取自 `samples/Console`。
- 两个模板共享 `templates/SqlSugar` 和 `templates/EventBus`。数据库示例只读，生成项目的测试使用独立配置。RabbitMQ 联调只传入本机专用虚拟主机的凭据。修改驱动选择时同步验证双模板的实际包引用、默认禁用和组合启动。
- `tests/ZStack.TemplateTests` 使用隔离的 CLI 目录和包缓存。通过 `eng/verify.ps1` 运行时直接安装本次构建的包，单独执行 `dotnet test` 时会在临时目录重新打包。
- 设计约定与迁移说明见 [架构设计](docs/architecture/新一代架构设计方案.md)。旧版复盘仅作为历史行为记录。

## 开发和验证

在根目录运行 `dotnet build ZStack.Framework.slnx -c Release` 和 `dotnet test ZStack.Framework.slnx -c Release --no-build`。完整检查依次运行 `pwsh -NoProfile -File ./eng/verify.ps1` 与 `pwsh -NoProfile -File ./eng/check-api.ps1`。版本、基线和标签规则见[发布说明](eng/README.md)。本地包在 `artifacts/packages`，验证不需要对外发布。使用 `eng/verify-runtime.ps1 -WithDeployment` 联调时，每个目标必须提供独立的主库和租户测试库。Redis 用例仅允许专用回环实例。参见 [实库验证](README.md#实库验证)。

两个目标为 `net10.0` 和 `net11.0`。依赖版本在 `Directory.Packages.props` 维护。公开扩展位于所属包命名空间。新增行为应包含对应测试，并保持每个宿主和作用域独立。

Git 提交消息使用简体中文，遵循约定式提交规范。
