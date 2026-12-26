# 从旧版 Serilog 集成迁移

## 替换入口

| 旧用法 | 新用法 |
|---|---|
| `AppHostBuilder.CreateHostBuilder` 或 Web 的 `Inject()` 配置 Serilog | 应用创建原生 builder，完成配置加载，调用 `builder.Services.AddZStackSerilog(builder.Configuration)` |
| `SerilogLogger.CreateConsoleAppLogger()` | `using var logger = new ConfigurationManager().CreateZStackSerilog()` |
| `SerilogLogger.CreateConfigurationLogger(...)` | 传入宿主已有配置，独立程序用 `configuration.CreateZStackSerilog()` |
| 全局 `App.Logger` 和 `Log.Logger` | 构造函数注入 `ILogger<T>` 或 `Serilog.ILogger` |
| `ShortSourceContextEnricher` | 自动从 `SourceContext` 提取最后一段，保留指定的短名称 |
| 使用 `WriteTo:Hangfire` 或第二次调用 `AddSerilog` | 注册任务控制台并追加 `(sp, sinks) => sinks.ZStackHangfire(sp)`。见[接入说明](../../src/ZStack.Logging.Serilog/README.md) |

## 配置和切换

1. 旧版程序自行加载的 `logger.json` 和 `logger.Production.json` 可以并入宿主的 `appsettings` 文件。选择 [ZStack.Configuration](../../src/ZStack.Configuration/README.md) 后，也可放入 `Configuration/defaults/logger.json` 与 `Configuration/environments/Production/logger.json`。在日志注册前调用 `builder.AddZStackDirectoryDefaults()`。另外保留环境变量和命令行的优先级。
2. 对照 [Schema](../../schemas/serilog.schema.json) 和[示例](../../samples/SerilogDemo/appsettings.json)迁移级别、属性与输出。支持内置 Console、File 和可选 FromLogContext。旧配置中的扩展程序集、自定义丰富器、动态级别开关等需要逐项调整。配置不通过反射加载外部类型。需要其他接收器时从注册回调追加。已有自主维护的原生 Serilog 管道可以继续独立使用。
3. 检查日志去向和权限。文件相对宿主内容根目录，默认不删除历史文件。选择 `--serilog` 生成日志模板。`--hangfire-serilog` 已经同时引入通用日志和任务输出。`--opentelemetry` 独立控制指标和追踪。关联标识由当前 Activity 提供。
4. 用测试凭据校验控制台、文件和任务控制台。对比同一操作的事件数、分类、级别、TraceId 与告警依赖。业务代码改用具名字段，明确指定需要额外遮盖的字段。异常只保留类型。滚动升级时为各实例设置独立文件。

回退时恢复原应用版本和对应配置，检查两套程序是否指向不同日志文件、监控是否恢复以及历史日志访问范围。
