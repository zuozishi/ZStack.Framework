using System.Diagnostics;
using EasyNetQ;
using EasyNetQ.Consumer;
using EasyNetQ.SystemMessages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ZStack.Messaging.EasyNetQ;

internal delegate Task TransferError(string queue, Error error, CancellationToken token);

internal sealed class DeliveryProcessor(IServiceScopeFactory scopes, ISerializer serializer, ITypeNameSerializer typeNames,
    IErrorMessageSerializer errorMessages, EventBusOptions options, TransferError transfer, ILogger logger)
{
    public MessageHandler Create(Route route, CancellationToken stopping, Task ready)
    {
        var wireType = typeNames.Serialize(route.MessageType);
        return async (body, properties, info, cancellation) =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping, cancellation);
            var token = lifetime.Token;
            try
            {
                // 其他队列还在声明时，代理可能已经送来积压消息。全部订阅就绪后再执行业务。
                await ready.WaitAsync(token).ConfigureAwait(false);
                for (var attempt = 0; ; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    using var activity = MessageTracing.Consume(properties, attempt);
                    object value;
                    try
                    {
                        // 只用显式注册的 CLR 类型。拒绝从外部消息头动态加载类型。
                        if (properties.Type != wireType)
                        {
                            throw new FormatException();
                        }

                        value = serializer.BytesToMessage(route.MessageType, body) ?? throw new FormatException();
                    }
                    catch (Exception)
                    {
                        activity?.SetStatus(ActivityStatusCode.Error);
                        return await MoveAsync(route, body, properties, info, "InvalidMessage", token).ConfigureAwait(false);
                    }

                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await route.Invoke(scope.ServiceProvider, value, token).ConfigureAwait(false);
                        activity?.SetStatus(ActivityStatusCode.Ok);
                        return AckStrategies.AckAsync;
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        activity?.SetStatus(ActivityStatusCode.Error);
                        if (attempt >= options.MaxRetries)
                        {
                            return await MoveAsync(route, body, properties, info, ex.GetType().Name, token).ConfigureAwait(false);
                        }

                        activity?.Stop();
                        logger.LogWarning("EventBus 队列 {Queue} 消费失败，准备第 {Retry} 次重试。", route.Queue, attempt + 1);
                        await Task.Delay(options.RetryDelay, token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                return AckStrategies.NackWithRequeueAsync;
            }
            catch (Exception)
            {
                // 不把异常、参数、原始负载或连接信息交给日志。转存失败绝不确认原消息。
                logger.LogError("EventBus 队列 {Queue} 的错误转存未确认，原消息将重新入队。", route.Queue);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                return AckStrategies.NackWithRequeueAsync;
            }
        };
    }

    private async Task<AckStrategyAsync> MoveAsync(Route route, ReadOnlyMemory<byte> body, MessageProperties properties,
        MessageReceivedInfo info, string reason, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var target = route.IsError ? options.FailedErrors : options.Errors;
        var error = new Error(info.RoutingKey, info.Exchange, route.Queue, reason,
            errorMessages.Serialize(body.ToArray()), DateTime.UtcNow, properties);
        await transfer(target, error, token).ConfigureAwait(false);
        logger.LogWarning("EventBus 队列 {Queue} 的消息已转至 {Target}。", route.Queue, target);
        return AckStrategies.AckAsync;
    }
}
