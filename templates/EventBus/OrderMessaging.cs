using System.Collections.Concurrent;
using EasyNetQ;
using EasyNetQ.AutoSubscribe;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ZStack.Messaging.EasyNetQ;

public static class OrderMessaging
{
    internal const string Topic = "orders.submitted";

    public static bool AddOrderMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        // Exists() 会忽略 JSON 空对象。保留显式空配置，让启动校验报告缺失字段。
        var section = configuration.GetChildren()
            .FirstOrDefault(child => child.Key.Equals("EventBus", StringComparison.OrdinalIgnoreCase));
        if (section is null)
        {
            return false;
        }

        services.AddZStackEasyNetQ(section)
            .AddZStackConsumer<OrderSubmitted, OrderSubmittedConsumer>("Orders.OrderSubmitted", topic: Topic);
        services.AddSingleton<OrderPublisher>();
        return true;
    }
}

public sealed record OrderSubmitted(Guid OrderId);

public sealed class OrderPublisher(IBus bus)
{
    // 仅跟踪本宿主主动等待的演示消息。普通发布无需保留订单状态。
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _pending = new();

    public Task<Guid> PublishAsync(CancellationToken cancellationToken) =>
        PublishAsync(Guid.NewGuid(), cancellationToken);

    private async Task<Guid> PublishAsync(Guid orderId, CancellationToken cancellationToken)
    {
        await bus.PubSub.PublishAsync(new OrderSubmitted(orderId),
            options => options.WithTopic(OrderMessaging.Topic), cancellationToken);
        return orderId;
    }

    public async Task<Guid> PublishAndWaitAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var orderId = Guid.NewGuid();
        var receipt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // 消费者可能在发布确认之前收到消息。
        _pending[orderId] = receipt;
        try
        {
            await PublishAsync(orderId, timeout.Token);
            await receipt.Task.WaitAsync(timeout.Token);
            return orderId;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested &&
                                                 !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("EventBus 演示超时，其他实例可能已消费该消息。");
        }
        finally
        {
            _pending.TryRemove(orderId, out _);
        }
    }

    internal void RecordReceipt(Guid orderId)
    {
        if (_pending.TryGetValue(orderId, out var receipt))
        {
            receipt.TrySetResult();
        }
    }
}

public sealed class OrderSubmittedConsumer(OrderPublisher publisher, ILogger<OrderSubmittedConsumer> logger)
    : IConsumeAsync<OrderSubmitted>
{
    public Task ConsumeAsync(OrderSubmitted message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation("OrderSubmitted | received={OrderId}", message.OrderId);
        publisher.RecordReceipt(message.OrderId);
        return Task.CompletedTask;
    }
}
