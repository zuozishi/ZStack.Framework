# ZStack Console

安装该模板包后运行 `dotnet new zstack-console -n ImportJob -f net10.0`。支持 `net10.0` 和 `net11.0`，默认选择 `net10.0`。

还原源需包含对应版本的 `ZStack.Configuration` 和 Microsoft.Extensions.Hosting。进入生成目录后运行 `dotnet run -- --Import:BatchSize=250`。默认批量大小为 100，允许范围为 1 到 1000。应用在启动时校验配置，校验失败返回退出码 1。

使用 `--sqlsugar` 启用 SQLite 内存库，或通过 `--sqlsugar-provider` 选择 `sqlite`、`postgresql`、`mysql`、`sqlserver`、`oracle`、`kingbase`。服务端驱动需配置 `ConnectionStrings__Orders`。详见生成的 `SQLSUGAR.md`。

添加 `--eventbus` 启用 RabbitMQ 示例。无 `EventBus` 配置时可离线运行。配置后用 `--EventBusDemo:Publish=true` 验证一次收发，或用 `--EventBusDemo:Listen=true` 常驻消费，详见生成的 `EVENTBUS.md`。

使用 `--cache memory` 或 `--cache redis` 选择通用缓存。批次示例记录缓存的生成时间。Redis 需配置 `Cache__Prefix` 和 `ConnectionStrings__Cache`，详见生成的 `CACHE.md`。

添加 `--qingtui` 可引用 `ZStack.QingTui`。提供 `QingTuiClient` 配置后才注册客户端。可复用 `--cache memory`，组合 `--cache redis` 时还需提供 `QingTuiCache__Key` 才能启用轻推。生成后参阅 `QINGTUI.md`。

使用 `--serilog` 启用结构化日志、分类级别和敏感字段脱敏。`--hangfire-serilog` 会同时启用通用日志与任务控制台输出，详见生成的 `SERILOG.md`。

使用 `--opentelemetry` 可为导入批次添加指标与追踪。设置 `OTEL_EXPORTER_OTLP_ENDPOINT` 后导出，默认无网络导出。无需 ASP.NET Core 运行时。

添加 `--hangfire` 可生成持续运行的后台任务和进度条。`--hangfire-storage memory|redis|postgresql|sqlserver` 选择存储，`--hangfire-serilog` 启用任务日志。任意一个选项即可启用后台任务。持久化存储通过 `ConnectionStrings__Jobs` 配置，关系库默认关闭自动建表。生成后参阅 `HANGFIRE.md`，可运行 `dotnet run -- --Jobs:RunOnce=true` 验证一次心跳。
