# 从 ZStack.AspNetCore.EventBus 迁移

新包 [ZStack.Messaging.EasyNetQ](../../src/ZStack.Messaging.EasyNetQ/README.md) 可独立用于 Console、Worker 和 Web API。只在使用消息的项目中引用该包。旧集成与新集成请放在不同进程中验证，防止重复创建总线和订阅。

## 1. 核对契约与配置

从现有代理导出虚拟主机、交换器、绑定、队列参数、消费者和积压清单。在隔离环境记录一份去掉业务敏感信息的消息体、类型头和路由键。先确认对应服务的所有者，再安排切换。

| 旧版 | 新版 |
|---|---|
| 自动发现组件和 `AddZStackEventBus` | 由应用调用 `AddZStackEasyNetQ(configuration.GetRequiredSection("EventBus"))` |
| 消费者扫描 | `AddZStackConsumer<TMessage, TConsumer>("旧订阅ID")`，同步接口使用 `AddZStackSyncConsumer`。每次尝试独立创建并异步释放作用域 |
| `EventBus:Host` 和 `EventBus:Port` | 改成 `EventBus:Hosts:0:Host` 和 `EventBus:Hosts:0:Port`。按相同结构追加节点 |
| 全局 `Ssl` 或节点证书选项 | 在每个需要 TLS 的节点上配置 `Ssl.Enabled`、`Ssl.ServerName`、端口和吊销检查。使用系统信任链。需要客户端证书的环境先单独验证 |
| `IBus.PubSub.PublishAsync` | 沿用 EasyNetQ 接口。普通发布默认开启确认、持久化和强制路由。业务端应处理取消、超时和不可路由的失败 |
| `AddEventBusErrorHandler` 及 `OnError` | 改用 `AddZStackErrorHandler` 与 `HandleAsync`，或注册委托。处理器按注册顺序执行，整组失败时重试 |
| `ManagementUrl` | 管理端 API 由确需管理权限的应用单独注册。请从消息连接节移除该字段，业务收发不需要管理端凭据 |

以[示例配置](../../samples/EventBusDemo/appsettings.json)和[配置 Schema](../../schemas/eventbus.schema.json)为准。未知字段会阻止启动。使用机密源补充用户名和密码。宿主首次校验后固定配置，更换凭据后需要重启。

## 2. 保护已存在的队列

旧版自动订阅以 `处理器短名.消息短名` 为 ID，例如 `GreetingEventHandler.GreetingEvent`。新版本要求显式提供稳定 ID。

| 旧消息约定 | 交换器 | 队列 |
|---|---|---|
| 前缀为 `demo`，类型名为 `Orders.GreetingEvent` | `demo:Orders.GreetingEvent` | `demo:Orders.GreetingEvent:GreetingEventHandler` |
| 使用 `[Queue("ZStackTemplateEvents")]` | `ZStackTemplateEvents` | `ZStackTemplateEvents_GreetingEventHandler.GreetingEvent` |

- 保留交换器、队列类型和主题。带显式 Queue 名称的消息跳过前缀。隔离测试优先使用独立虚拟主机，单纯更改前缀不能隔离这类消息。
- 使用 `queueName` 可以指定历史物理队列名。默认绑定主题为 `#`。累加绑定不会移除旧绑定，变更主题时先核对既有绑定。
- 旧客户端和新消费者必须共享相同的 EasyNetQ 消息类型标识。先保留原始命名空间、程序集名、类型名和 JSON 属性。不要依靠改队列名解决类型不匹配。一个队列绑定一种具体消息类型。
- 默认错误队列为 `default:Default_Error_Queue`。旧版读取器可能连到 `:Default_Error_Queue`。分别检查两处积压。需要接管特殊队列时，以 `ErrorQueueName` 指定完整名称。业务消息失败后通过 RabbitMQ 默认交换器直接转到错误队列。依赖旧错误交换器旁路绑定的系统需要预先调整。
- 每次出错重试会重建消息和处理器作用域。超时、断线和重投仍可能重复执行。按业务键保留去重记录，尤其要检查多错误处理器中先成功的操作。

## 3. 验证、切换与回退

先在空的测试虚拟主机上按[联调说明](../../README.md#eventbus-示例与联调)运行打包测试。再在隔离副本用历史消息分别验证新旧消费者，比较成功确认、失败转存、积压和重投结果。仅通过测试代理验证无法证明存量队列已兼容。

停用旧消费者并核对未确认投递。在新消费者完成订阅后再逐步切换发布方。监控失败、未确认数和两级错误队列。需要回退时，暂停新发布与新消费者，核对处理中消息和已落库的记录，恢复旧消费者与原绑定，确认就绪后恢复发布。不要自动清空历史队列或重放错误消息。
