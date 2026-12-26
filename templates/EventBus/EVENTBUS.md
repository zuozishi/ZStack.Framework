# RabbitMQ 订单事件

`OrderMessaging.cs` 在提供 `EventBus` 配置后注册 EasyNetQ 发布端和订单消费者。省略整个配置节可以离线运行。配置节为空对象或缺少必要字段时，宿主会在启动时报告配置错误。

## 本机配置

使用专用的 RabbitMQ 虚拟主机。为测试账号授予该虚拟主机的配置、写入和读取权限，通过机密配置源提供 `EventBus:UserName` 和 `EventBus:Password`。对应的环境变量为 `EventBus__UserName` 和 `EventBus__Password`。请勿将凭据写入命令行、日志或仓库。

以下命令假设本机已有 `zstack_test_bus` 虚拟主机。按本机实例调整端口，然后选择对应项目的运行命令。

```powershell
$env:EventBus__Hosts__0__Host = '127.0.0.1'
$env:EventBus__Hosts__0__Port = '5672'
$env:EventBus__VirtualHost = 'zstack_test_bus'
```

## Console

```powershell
$env:EventBus__Prefix = 'orders-console-dev'
dotnet run -- --EventBusDemo:Publish=true
```

普通启动不会自动发布消息。演示开关会发布一条 `OrderSubmitted`，在 20 秒内观察到本实例消费同一订单时输出 `EventBusDemo | published=1 received=1`。可用 Ctrl+C 取消。若同时启用了 Hangfire，单次运行时加上 `--Jobs:RunOnce=true`。

只需常驻消费时，运行 `dotnet run -- --EventBusDemo:Listen=true`，按 Ctrl+C 退出。未配置连接就请求发布或监听时，进程以退出码 1 结束。

## Web API

```powershell
$env:EventBus__Prefix = 'orders-api-dev'
dotnet run --project src -- --environment=Development --urls http://127.0.0.1:5080
```

在另一个终端运行 `Invoke-RestMethod -Method Post -Uri http://127.0.0.1:5080/api/examples/eventbus`。示例入口仅在 Development 映射，未配置连接时返回 503。发布调用成功后返回 202 和 `orderId`。可在消费实例的日志中查找 `OrderSubmitted | received=<orderId>`，确认处理器收到了对应消息。

## 消费与重试

- 发布与订阅使用主题 `orders.submitted`，订阅标识为 `Orders.OrderSubmitted`。订阅启动会创建持久队列。不同应用和环境应使用独立前缀。跨项目收发时，将 `OrderSubmitted` 放入双方引用的同一契约程序集，并对齐虚拟主机、前缀和主题。
- 同一服务的多个副本共享队列，消息可能由其中任意一个副本消费。Console 回环演示应单独运行并使用独立前缀。超时后先核对各实例的消费记录，再决定是否重发。
- 默认发布确认只说明 RabbitMQ 处理了发布。断线和重试可能导致重复投递。接入业务时按稳定的订单标识去重，对错误队列中的原始消息限制访问权限。
