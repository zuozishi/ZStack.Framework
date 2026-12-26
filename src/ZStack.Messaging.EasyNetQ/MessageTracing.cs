using System.Diagnostics;
using System.Text;
using EasyNetQ;
using EasyNetQ.Producer;

namespace ZStack.Messaging.EasyNetQ;

internal static class MessageTracing
{
    private static readonly ActivitySource Source = new("ZStack.Messaging.EasyNetQ");
    private const string Header = "traceparent";

    public static ProduceDelegate Producer(ProduceDelegate next) => async context =>
    {
        using var activity = Source.StartActivity("EventBus.Publish", ActivityKind.Producer);
        if (activity is null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        activity.SetTag("messaging.system", "rabbitmq");
        activity.SetTag("messaging.operation.type", "send");
        var properties = context.Properties;
        if (activity.IdFormat == ActivityIdFormat.W3C && properties.Headers?.ContainsKey(Header) != true)
        {
            // 调用方可以复用消息或自行提供传播头。不要修改原始字典，也不传播 Baggage。
            var headers = properties.Headers is null ? [] : new Dictionary<string, object>(properties.Headers);
            headers[Header] = activity.Id!;
            context = context with { Properties = properties with { Headers = headers } };
        }
        try
        {
            await next(context).ConfigureAwait(false);
            activity.SetStatus(ActivityStatusCode.Ok);
        }
        catch
        {
            activity.SetStatus(ActivityStatusCode.Error);
            throw;
        }
    };

    public static Activity? Consume(MessageProperties properties, int attempt)
    {
        if (!Source.HasListeners())
        {
            return null;
        }

        ActivityContext parent = default;
        if (properties.Headers?.TryGetValue(Header, out var raw) == true)
        {
            var value = raw switch
            {
                byte[] { Length: 55 } bytes => Encoding.ASCII.GetString(bytes),
                string { Length: 55 } text => text,
                _ => null
            };
            ActivityContext.TryParse(value, null, isRemote: true, out parent);
        }
        return Source.StartActivity("EventBus.Consume", ActivityKind.Consumer, parent)?
            .SetTag("messaging.system", "rabbitmq")
            .SetTag("messaging.operation.type", "process")
            .SetTag("zstack.messaging.attempt", attempt + 1);
    }
}
