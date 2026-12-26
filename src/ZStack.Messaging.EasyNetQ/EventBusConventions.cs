using System.Reflection;
using System.Text;
using EasyNetQ;
using EasyNetQ.SystemMessages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ZStack.Messaging.EasyNetQ;

internal static class Names
{
    public static bool Valid(string? value, bool allowReserved = false) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim() == value &&
        (allowReserved || !value.StartsWith("amq.", StringComparison.OrdinalIgnoreCase)) && Topic(value);

    public static bool Topic(string value) => !value.Any(char.IsControl) && Encoding.UTF8.GetByteCount(value) <= 255;

    public static string Require(string value) =>
        Valid(value) ? value : throw new InvalidOperationException("EventBus 的队列或交换器名称无效，请检查前缀、保留名和 UTF-8 长度。");
}

internal sealed class EventBusConventions : Conventions
{
    public EventBusConventions(ITypeNameSerializer serializer, IOptions<EventBusOptions> settings) : base(serializer)
    {
        var options = settings.Value;
        var prefix = options.Prefix;
        var errors = options.Errors;
        static string? AttributeName(Type type) => type.GetCustomAttribute<QueueAttribute>()?.Name;
        string Exchange(Type type) => Names.Require(AttributeName(type) is { Length: > 0 } name
            ? name : $"{prefix}:{type.Namespace}.{type.Name}");

        ExchangeNamingConvention = Exchange;
        TopicNamingConvention = _ => "";
        QueueTypeConvention = type => type.GetCustomAttribute<QueueAttribute>()?.Type;
        // 保留旧版队列名。普通消息只取订阅 ID 第一段，启动前对最终名称做冲突检查。
        QueueNamingConvention = (type, id) =>
        {
            if (AttributeName(type) is { Length: > 0 } name)
            {
                return Names.Require(string.IsNullOrEmpty(id) ? name : $"{name}_{id}");
            }
            return Names.Require(string.IsNullOrEmpty(id)
                ? serializer.Serialize(type)
                : $"{Exchange(type)}:{id.Split('.')[0]}");
        };
        RpcRoutingKeyNamingConvention = serializer.Serialize;
        RpcRequestExchangeNamingConvention = _ => "easy_net_q_rpc";
        RpcResponseExchangeNamingConvention = _ => "easy_net_q_rpc";
        RpcReturnQueueNamingConvention = _ => "easynetq.response." + Guid.NewGuid();
        ErrorQueueNamingConvention = _ => errors;
        ErrorExchangeNamingConvention = info => Names.Require($"{prefix}:ErrorExchange_{info.RoutingKey}");
    }
}

internal sealed record Route(Type MessageType, string Queue, string? Exchange, string? QueueType, string Topic,
    Func<IServiceProvider, object, CancellationToken, Task> Invoke)
{
    public bool IsError => MessageType == typeof(Error);

    public static List<Route> Plan(IEnumerable<Subscription> subscriptions, IConventions conventions,
        EventBusOptions settings, bool readErrors)
    {
        var queues = new HashSet<string>(StringComparer.Ordinal) { settings.Errors, settings.FailedErrors };
        var result = new List<Route>();
        if (readErrors)
        {
            result.Add(new(typeof(Error), settings.Errors, null, null, "", HandleErrorsAsync));
        }
        foreach (var definition in subscriptions)
        {
            var type = definition.MessageType;
            var name = definition.QueueName ?? conventions.QueueNamingConvention(type, definition.Id);
            if (!queues.Add(name))
            {
                throw new InvalidOperationException($"EventBus 队列 {name} 与现有队列冲突，请显式指定不同队列。");
            }
            var queueType = conventions.QueueTypeConvention(type);
            if (queueType is not (null or "" or "classic" or "quorum"))
            {
                throw new InvalidOperationException("EventBus 仅支持 classic 或 quorum 队列。");
            }
            result.Add(new(type, name, conventions.ExchangeNamingConvention(type), queueType,
                definition.Topic, definition.Invoke));
        }
        return result;
    }

    private static async Task HandleErrorsAsync(IServiceProvider scope, object value, CancellationToken token)
    {
        foreach (var handler in scope.GetServices<IEventBusErrorHandler>())
        {
            token.ThrowIfCancellationRequested();
            await handler.HandleAsync((Error)value, token).ConfigureAwait(false);
        }
    }
}
