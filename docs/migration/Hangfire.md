# 从旧版 Hangfire 集成迁移

## 对照旧入口

| 旧版 | 新版 |
|---|---|
| `ZStack.AspNetCore.Hangfire`、`AddZStackHangire` | 安装 [ZStack.Hangfire](../../src/ZStack.Hangfire/README.md)。显式注册存储与客户端，执行节点另调用 `AddZStackHangfireServer()` |
| `RegisterHangireJobs` 遍历 `IHangfireJob` 实例 | `AddZStackRecurringJob<T>(jobId, cron, timeZone, queue)`。登记端配置元数据，执行端按作用域解析具体类型 |
| `HangfireJobBase<T>`、全局 `App`、`PerformingContext?` | 用构造函数注入业务服务和 `ILogger<T>`。实现 `IHangfireJob.RunAsync(PerformContext, CancellationToken)` |
| `RecurringJob`、`BackgroundJob` 静态入口 | 注入 `IRecurringJobManager`、`IBackgroundJobClient`。需要触发并返回任务 ID 时使用 `IRecurringJobManagerV2.TriggerJob` |
| MemoryStorage、Redis、PostgreSql 包 | 内存使用 `Hangfire.InMemory`。按需安装 [Redis](../../src/ZStack.Hangfire.Redis/README.md)、[PostgreSQL](../../src/ZStack.Hangfire.PostgreSql/README.md) 或 [SQL Server](../../src/ZStack.Hangfire.SqlServer/README.md) 存储包。自定义存储可继续使用 `AddZStackHangfire` 工厂 |
| Serilog 任务日志 | [ZStack.Hangfire.Serilog](../../src/ZStack.Hangfire.Serilog/README.md) 提供 `AddZStackHangfireSerilog()` 和同步写入目标 `.WriteTo.ZStackHangfire(sp)` |
| 模板心跳 | [Console 和 Web API 模板](../../templates/README.md#选配-hangfire)可选 Worker、持久化驱动和日志，Web API 还可生成只读 Dashboard |
| `HangfireJobBase<T>.ProgressBarFactory` | 引用 [ZStack.Hangfire.Console](../../src/ZStack.Hangfire.Console/README.md)，调用 `AddZStackHangfireConsole()`，将 `Hangfire.Console.Extensions.IProgressBarFactory` 注入任务构造函数 |
| 可选管理界面 | Web 应用引用 [ZStack.Hangfire.AspNetCore](../../src/ZStack.Hangfire.AspNetCore/README.md)，指定授权策略后映射。默认为只读 |

## 迁移配置

保留 `Hangfire:Server` 的线程数、队列、名称、心跳和超时设置。新增 `RetryAttempts` 与 `RetryDelaysInSeconds`。对照[配置样例](../../samples/HangfireDemo/appsettings.json)和 [Schema](../../schemas/hangfire.schema.json)检查字段，未知字段会在启动校验时被拒绝。

将旧 `Hangfire:ConnectionString` 移到应用的机密配置，按选用的存储传给工厂。将 `MemoryStorage`、`Redis`、`PostgreSql` 专属字段移出 `Hangfire`，在工厂内映射到原生选项。逐项核对 Redis DB、前缀、不可见时间、PostgreSQL Schema 和初始化权限。保留 `Hangfire:Console` 的 `ExpireIn`、`FollowJobRetentionPolicy`、`PollInterval` 和三种颜色。旧文档里的 `FollowResult` 请改为 `FollowJobRetentionPolicy`。

按存储类型选择 `AddZStackHangfireRedis`、`AddZStackHangfirePostgreSql` 或 `AddZStackHangfireSqlServer`。各入口都接受连接串、Hangfire 配置节和原生选项回调。Redis 连接由宿主管理，DB 默认取自连接串。关系库默认关闭自动建表，先在专用库单节点初始化，再用相同 Schema 连接。重新登记周期任务不会搬迁其他存储里的队列和历史记录。

执行端和管理站点分别在存储注册之后调用 `AddZStackHangfireConsole()`。创建进度条与更新百分比仍使用 `bars.Create("导入")` 和 `bar.SetValue(50)`。任务捕获取消或失败时保留当前进度，重试会创建单独的进度记录。需要多个进度条时应分别命名。原生 `UseConsole()` 和 `AddHangfireConsoleExtensions()` 由集成入口替代，移除旧的重复注册。启用 Serilog 的 Worker 只需调用 `AddZStackHangfireSerilog()` 并配置写入目标。检查消息脱敏和任务保留期限。

心跳示例保留 `zstack-template-heartbeat` 和 `*/5 * * * *`。旧基类默认使用机器本地时区，新版要求显式提供时区。独立示例选用 `Asia/Hong_Kong`，新模板选用 UTC。迁移时替换为原执行节点实际使用的时区，并在目标系统核对下一次执行时间。

## 切换与回退

1. 记录各个 JobId、Cron、时区、队列、下次执行时间、消费节点、存储版本和待执行数量。保留存储快照，在隔离副本测试旧任务的反序列化。版本、类型名、程序集名和方法签名都可能影响结果。
2. 如果旧任务不能由新 Worker 读取，保持旧执行器排空旧队列，或先交付兼容旧签名的过渡实现。不要让新执行器抢占未知任务。确认旧的重试任务、延迟任务和业务幂等策略。
3. 将周期登记权移交给唯一版本。新登记会更新相同 ID 的记录，未在代码中登记的旧记录仍可能被调度。多个定义逐条写入，启动失败时逐条核对已生效的变更。
4. 在独立队列验证新任务的实际处理、重试和停机取消，检查授权访问和失败记录，再扩大流量。回退时先停新登记和新投递，核对在途任务，恢复旧定义与执行器。对已完成的业务副作用单独核对和补偿。

[存储联调测试](../../tests/ZStack.Hangfire.IntegrationTests/StorageTests.cs)验证新代码在两个宿主间重新打开同一存储。旧生产任务、Redis 集群故障、数据库升级和业务回退演练仍需使用目标环境的副本验证。
