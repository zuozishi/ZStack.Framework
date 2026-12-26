# ZStack Web API

安装该模板包后运行 `dotnet new zstack-webapi -n Orders.Api -f net10.0`。支持 `net10.0` 和 `net11.0`，默认选择 `net10.0`。

默认应用只引用 `ZStack.AspNetCore`。添加 `--directory-config` 可启用 `ZStack.Configuration` 并生成订单配置。还原源需包含对应版本的运行库及测试依赖。

使用 `--exceptions` 为缺失订单返回 HTTP 404 和业务码 10001。`--unify-result` 将订单数据放入 `result` 字段，保留原始健康检查。两项可分别选择，具体响应格式见生成的 `RESULTS.md`。

使用 `--openapi` 添加 JSON 文档，或使用 `--scalar` 同时添加交互界面。默认仅在开发环境开放。运行 `dotnet run --project src -- --environment Development --urls http://127.0.0.1:5080`，访问 `/openapi/default.json` 或 `/scalar/`。分组和访问策略见生成的 `OPENAPI.md`。

进入生成目录，运行 `dotnet test` 后执行 `dotnet run --project src -- --urls http://127.0.0.1:5080`。可访问 `/api/health` 和 `/api/orders/1`。测试使用本机动态端口，无需外部服务。

使用 `--sqlsugar` 启用 SQLite 内存库，或通过 `--sqlsugar-provider` 选择 `sqlite`、`postgresql`、`mysql`、`sqlserver`、`oracle`、`kingbase`。服务端驱动需配置 `ConnectionStrings__Orders`。详见生成的 `SQLSUGAR.md`。

添加 `--eventbus` 启用 RabbitMQ 发布端和消费者，详见生成的 `EVENTBUS.md`。开发环境可通过 `GET /api/examples/sqlsugar` 做只读查询，通过 `POST /api/examples/eventbus` 发布演示订单。两个选项可以独立启用。

使用 `--cache memory` 或 `--cache redis` 添加 `GET /api/examples/cache`。Redis 需配置 `Cache__Prefix` 和 `ConnectionStrings__Cache`，详见生成的 `CACHE.md`。

添加 `--qingtui` 可引用 `ZStack.QingTui`。提供 `QingTuiClient` 配置后才注册客户端。可复用 `--cache memory`，组合 `--cache redis` 时还需提供 `QingTuiCache__Key` 才能启用轻推。生成后参阅 `QINGTUI.md`。

使用 `--serilog` 启用结构化日志、分类级别和敏感字段脱敏。`--hangfire-serilog` 会同时启用通用日志与任务控制台输出，详见生成的 `SERILOG.md`。

使用 `--opentelemetry` 可启用请求指标和追踪。访问 `/api/examples/telemetry` 查看 Trace ID。设置 `OTEL_EXPORTER_OTLP_ENDPOINT` 后导出，默认无网络导出。

添加 `--hangfire` 可启用后台任务和进度条。`--hangfire-storage memory|redis|postgresql|sqlserver` 选择存储，`--hangfire-serilog` 启用任务日志，`--hangfire-dashboard` 映射只读 `/hangfire`。任意一个选项即可启用后台任务。查看 Dashboard 需接入登录并授予 `JobReader` 角色。持久化存储通过 `ConnectionStrings__Jobs` 配置，关系库默认关闭自动建表。生成后参阅 `HANGFIRE.md`。
