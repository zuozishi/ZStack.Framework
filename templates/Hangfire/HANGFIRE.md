# 后台任务

`BackgroundJobs.cs` 登记五分钟心跳 `zstack-template-heartbeat`，使用 UTC 和默认队列。启动应用即启动 Worker。任务执行时间较长时，可在构造函数中注入 `IProgressBarFactory`，通过 `SetValue` 写入百分比。

## 存储

项目生成时已经选定驱动。内存模式无需连接串，退出即丢失任务。持久化存储从环境变量 `ConnectionStrings__Jobs` 或同名机密配置读取连接串。不要把密码写入仓库。

| 选定的驱动 | 可选设置 |
|---|---|
| Redis | `JobStorage__Prefix` 默认 `zstack:jobs:`，数据库编号从连接串的 `defaultDatabase` 读取 |
| PostgreSQL | `JobStorage__SchemaName` 默认 `hangfire` |
| SQL Server | `JobStorage__SchemaName` 默认 `HangFire` |

关系库须预先创建。空库首次初始化可在有权限的单一节点设置 `JobStorage__PrepareSchemaIfNecessary=true`，之后关闭。应用之间分别使用独立前缀或 Schema，避免同名任务互相覆盖。同一任务的生产者和执行者共用存储与可反序列化的任务类型。

## 运行

- Console 默认持续运行至 Ctrl+C。传入 `--Jobs:RunOnce=true` 可立即触发一次心跳，等本次任务成功后退出。复用旧任务库时可能同时处理其他到期任务。
- 若 Web 项目生成了 Dashboard，`/hangfire` 仅允许具有 `JobReader` 角色的已认证用户只读访问。请接入应用登录流程。测试中的模拟身份仅用于测试宿主，生成项目的测试使用独立内存存储。
- 若生成时选择了 Serilog，任务内的消息默认从 Information 级别开始写入任务控制台。避免在消息中包含凭据或敏感数据。重试会生成独立执行记录。
