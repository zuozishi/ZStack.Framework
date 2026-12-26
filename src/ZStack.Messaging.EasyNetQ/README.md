# ZStack.Messaging.EasyNetQ

在 .NET 10 和 .NET 11 的通用宿主、Worker 或 Web API 中接入 RabbitMQ。只依赖 EasyNetQ 及 Microsoft.Extensions。每个宿主管理自己的连接，应用显式选择发布、业务消费和错误队列消费。

## 从一条消息开始

在连接配置中指定节点与虚拟主机。使用宿主机密源提供 `EventBus:UserName` 和 `EventBus:Password`。默认 .NET 环境变量配置对应 `EventBus__UserName` 和 `EventBus__Password`。

```json
{
  "EventBus": {
    "Prefix": "orders-dev",
    "Hosts": [ { "Host": "127.0.0.1", "Port": 5672 } ],
    "VirtualHost": "/",
    "PrefetchCount": 16,
    "MaxRetries": 2,
    "RetryDelay": "00:00:01"
  }
}
```

在 `builder.Build()` 之前注册服务。仅发布时保留第一条注册。消费者与发布端共享消息契约，使用 EasyNetQ 默认 JSON 序列化器。

```csharp
using EasyNetQ;
using EasyNetQ.AutoSubscribe;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ZStack.Messaging.EasyNetQ;

builder.Services.AddZStackEasyNetQ(builder.Configuration.GetRequiredSection("EventBus"));
builder.Services.AddZStackConsumer<OrderCreated, Notify>("Notify.OrderCreated", topic: "orders.created");

public sealed record OrderCreated(long OrderId);

public sealed class Notify(ILogger<Notify> log) : IConsumeAsync<OrderCreated>
{
    public Task ConsumeAsync(OrderCreated message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        log.LogInformation("已收到订单创建事件");
        return Task.CompletedTask;
    }
}
```

发布方注入 EasyNetQ 的 `IBus`，将请求或作业的取消令牌传给发布操作。

```csharp
await bus.PubSub.PublishAsync(new OrderCreated(42),
    options => options.WithTopic("orders.created"), cancellationToken);
```

仅发布的宿主按需连接，不启动消费服务。先启动消费者创建并绑定持久队列，再启动发布方。普通发布默认开启持久化、强制路由和发布确认。没有匹配绑定时发布可能抛出 `PublishReturnedException`。发布确认只表示代理处理了发布，业务完成需由业务协议另外确认。

## 消费、重试和关闭

- `AddZStackConsumer<TMessage,TConsumer>(subscriptionId, topic, queueName)` 同时注册处理器和订阅。同步的 `IConsume<T>` 使用 `AddZStackSyncConsumer`。默认主题为 `#`。一个应用内订阅 ID 与实际队列名分别唯一。多个副本使用相同配置时竞争消费同一个队列。
- 宿主启动先在临时作用域解析处理器，构造函数应避免外部副作用。随后声明队列和交换器、建立绑定、等待首次消费就绪。任一订阅失败时撤销已启动的消费，不移除已声明的代理对象。就绪后连接恢复由 EasyNetQ 管理。
- 消息头的类型标识必须与注册的具体消息类型匹配。每次尝试重新反序列化并创建异步作用域，处理和释放成功后才确认原投递。失败在当前投递内延时重试。未知类型或格式错误直接进入错误处理。
- 重试用尽后，原始消息和属性以 `EasyNetQ.SystemMessages.Error` 封装，通过默认交换器投到持久错误队列。转存强制路由并等待发布确认。转存失败则退回原投递。停机取消正在执行的回调，处理器需响应传入的令牌。未完成的投递可由其他消费者接手。
- 重试次数按一次投递计算。断线重投、停机和发布确认结果不明均可能导致重复。应用应使用稳定业务键去重。数据库提交与消息发布没有跨资源原子性。

## 错误队列

默认保留错误消息，只有显式注册错误处理器才启动错误队列消费。错误处理器实现 `IEventBusErrorHandler.HandleAsync(Error, CancellationToken)`。

```csharp
builder.Services.AddZStackErrorHandler<StoreFailure>();
```

也可传入 `Func<Error, CancellationToken, Task>`。不同处理器按注册顺序执行，同一类型只注册一次。失败时整组重试，已成功的处理器可能再次运行。最终失败转至错误队列名加 `:Failed` 的独立队列，该队列由运维单独处理。模块日志没有原始负载、异常正文或凭据。错误队列含原始业务数据，请限制读取权限、设置保留策略，并检查应用和供应商的日志配置。

## 配置与迁移

| 选项 | 默认行为 |
|---|---|
| `Hosts` | 非空，每项有 `Host` 和可选的 `Port`，端口默认 5672。多节点可逐项设置 `Ssl.Enabled`、`Ssl.ServerName`、`Ssl.CheckCertificateRevocation`。TLS 端口需显式填写 |
| `VirtualHost`、`ClientName` | 默认虚拟主机 `/`，连接名称可选 |
| `Timeout`、`RequestedHeartbeat`、`ConnectIntervalAttempt` | 10 秒、10 秒、5 秒。使用 `hh:mm:ss`，范围 1 秒到 10 分钟。首次订阅共用一个启动超时 |
| `PrefetchCount`、`ConsumerDispatcherConcurrency` | 默认 50 和 1。并发上限不能超过预取数 |
| `MaxRetries`、`RetryDelay` | 默认重试 2 次、间隔 1 秒。允许 0 到 10 次，间隔 0 到 60 秒 |
| `PublisherConfirms`、`PersistentMessages`、`MandatoryPublish` | 普通发布均默认启用，按应用需要覆盖 |
| `Prefix`、`ErrorQueueName` | 默认前缀 `default`，默认错误队列 `{Prefix}:Default_Error_Queue`。可以覆盖完整错误队列名 |

旧版单个 `EventBus:Host` 和 `Port` 改为 `Hosts:0:Host`、`Hosts:0:Port`。不再扫描应用程序集。保留消息命名空间、程序集名、交换器与订阅标识。普通队列沿用 `{Prefix}:{命名空间}.{消息类型}:{订阅标识第一段}`，带 `[Queue("orders")]` 的队列使用 `orders_{完整订阅标识}`。也可以用 `queueName` 显式接管已知队列。操作前核对历史绑定、队列参数和积压消息，尤其是旧版的 `:Default_Error_Queue`。配置为启动快照，更改后重启宿主。
