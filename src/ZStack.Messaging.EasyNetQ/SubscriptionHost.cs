using EasyNetQ;
using EasyNetQ.Consumer;
using EasyNetQ.Events;
using EasyNetQ.Persistent;
using EasyNetQ.SystemMessages;
using EasyNetQ.Topology;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ZStack.Messaging.EasyNetQ;

internal sealed class SubscriptionHost(IAdvancedBus bus, IEventBus events, IConventions conventions,
    IOptions<EventBusOptions> settings, IEnumerable<Subscription> subscriptions, IServiceScopeFactory scopes,
    ISerializer serializer, ITypeNameSerializer typeNames, IErrorMessageSerializer errorMessages,
    ILogger<SubscriptionHost> logger) : IHostedService, IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly List<IAsyncDisposable> _consumers = [];
    private readonly Lock _gate = new();
    private Task? _shutdown;
    private bool _started;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_started || _shutdown is not null)
            {
                throw new InvalidOperationException("同一 EventBus 订阅服务不能重复启动。");
            }
            _started = true;
        }
        var options = settings.Value;
        var definitions = subscriptions.ToArray();
        cancellationToken.ThrowIfCancellationRequested();

        // 先完成依赖与物理队列名检查，任何一项失败都不能碰代理。
        bool readErrors;
        await using (var check = scopes.CreateAsyncScope())
        {
            foreach (var item in definitions)
            {
                _ = check.ServiceProvider.GetRequiredService(item.ConsumerType);
            }
            readErrors = check.ServiceProvider.GetServices<IEventBusErrorHandler>().Any();
        }
        var routes = Route.Plan(definitions, conventions, options, readErrors);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processor = new DeliveryProcessor(scopes, serializer, typeNames, errorMessages, options, TransferAsync, logger);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        timeout.CancelAfter(options.Timeout);
        var token = timeout.Token;
        try
        {
            await bus.EnsureConnectedAsync(PersistentConnectionType.Consumer, token).ConfigureAwait(false);
            if (readErrors)
            {
                await DeclareAsync(options.FailedErrors, null, token).ConfigureAwait(false);
            }
            else
            {
                await DeclareAsync(options.Errors, null, token).ConfigureAwait(false);
            }

            foreach (var route in routes)
            {
                token.ThrowIfCancellationRequested();
                var queue = await DeclareAsync(route.Queue, route.QueueType, token).ConfigureAwait(false);
                if (route.Exchange is { } exchange)
                {
                    await bus.ExchangeDeclareAsync(exchange, conventions.ExchangeTypeConvention(route.MessageType),
                        cancellationToken: token).ConfigureAwait(false);
                    await bus.QueueBindAsync(route.Queue, exchange, route.Topic, cancellationToken: token)
                        .ConfigureAwait(false);
                }

                await SubscribeAsync(queue, processor.Create(route, _stop.Token, ready.Task), options, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            ready.SetResult();
            logger.LogInformation("EventBus 已启动 {Count} 个订阅。", routes.Count);
        }
        catch (Exception ex)
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException($"EventBus 订阅启动失败（{ex.GetType().Name}），请检查连接、队列定义与权限。");
        }
    }

    private Task<Queue> DeclareAsync(string name, string? queueType, CancellationToken token) =>
        bus.QueueDeclareAsync(name, q =>
        {
            q.AsDurable(true).AsExclusive(false).AsAutoDelete(false);
            if (!string.IsNullOrEmpty(queueType))
            {
                q.WithArgument("x-queue-type", queueType);
            }
        }, token);

    private async Task SubscribeAsync(Queue queue, MessageHandler handler, EventBusOptions options, CancellationToken token)
    {
        // EasyNetQ 可在后台重连。首次启动后必须等到目标队列真的开始消费。
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var success = events.Subscribe<StartConsumingSucceededEvent>(e =>
        {
            if (e.Queue.Name == queue.Name)
            {
                ready.TrySetResult();
            }
            return Task.CompletedTask;
        });
        using var failure = events.Subscribe<StartConsumingFailedEvent>(e =>
        {
            if (e.Queue.Name == queue.Name)
            {
                ready.TrySetException(new InvalidOperationException("订阅未就绪。"));
            }
            return Task.CompletedTask;
        });
        var handle = await bus.ConsumeAsync(c => c.WithPrefetchCount(options.PrefetchCount)
            .WithConsumerDispatcherConcurrency(options.ConsumerDispatcherConcurrency)
            .ForQueue(queue, handler, _ => { })).ConfigureAwait(false);
        lock (_gate)
        {
            if (_shutdown is null)
            {
                _consumers.Add(handle);
                handle = null;
            }
        }
        if (handle is not null)
        {
            // 注册完成前宿主已经要求停机，当前句柄尚未交给统一释放流程。
            await handle.DisposeAsync().ConfigureAwait(false);
            throw new OperationCanceledException(token);
        }
        await ready.Task.WaitAsync(token).ConfigureAwait(false);
    }

    private Task TransferAsync(string queue, Error error, CancellationToken token)
    {
        var message = new Message<Error>(error, new MessageProperties { DeliveryMode = 2 });
        return bus.PublishAsync(Exchange.DefaultName, queue, mandatory: true, publisherConfirms: true, message, token);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _shutdown ??= ShutdownAsync();
            return _shutdown.WaitAsync(cancellationToken);
        }
    }

    private async Task ShutdownAsync()
    {
        // 取消本地派发后同时解除全部订阅。宿主停止超时不会丢失清理任务，释放时继续等待。
        var cancelled = _stop.CancelAsync();
        var pending = _consumers.Select(ReleaseAsync).Append(cancelled);
        await Task.WhenAll(pending).ConfigureAwait(false);
        _consumers.Clear();

        static async Task ReleaseAsync(IAsyncDisposable consumer) =>
            await consumer.DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _stop.Dispose();
    }
}
