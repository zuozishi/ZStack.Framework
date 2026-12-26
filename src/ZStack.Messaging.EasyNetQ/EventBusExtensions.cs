using EasyNetQ;
using EasyNetQ.AutoSubscribe;
using EasyNetQ.Producer;
using EasyNetQ.SystemMessages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ZStack.Messaging.EasyNetQ;

/// <summary>显式启用 RabbitMQ 连接和订阅，不扫描宿主程序集。</summary>
public static class EventBusExtensions
{
    /// <summary>注册 EasyNetQ 原生 IBus。仅发布时不会安装消费者服务。</summary>
    public static IServiceCollection AddZStackEasyNetQ(this IServiceCollection services, IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);
        var previous = services.FirstOrDefault(d => d.ServiceType == typeof(EventBusSetup));
        if (previous?.ImplementationInstance is EventBusSetup setup)
        {
            var original = setup.Section;
            if (ReferenceEquals(original, section) || (section.Path.Equals(original.Path, StringComparison.OrdinalIgnoreCase)
                && ReferenceEquals(section.GetReloadToken(), original.GetReloadToken())))
            {
                return services;
            }
            throw new InvalidOperationException("同一宿主只能绑定一个 EventBus 配置节。");
        }

        if (services.Any(d => !d.IsKeyedService && (d.ServiceType == typeof(IBus) ||
            d.ServiceType == typeof(IAdvancedBus) || d.ServiceType == typeof(IConventions))))
        {
            throw new InvalidOperationException("已存在 EasyNetQ 注册或命名规则，请只使用一个 EventBus 注册入口。");
        }

        var registration = new EventBusSetup(section);
        services.AddSingleton(registration);
        services.AddOptions<EventBusOptions>().Configure(registration.Bind).ValidateOnStart();
        services.AddSingleton<IValidateOptions<EventBusOptions>>(registration);
        services.TryAddSingleton<IOptions<EventBusOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptionsMonitor<EventBusOptions>>().CurrentValue));
        // 沿用 EasyNetQ 的拦截器管道。宿主已提供的生产管道优先。
        services.TryAddSingleton(_ => new ProducePipelineBuilder()
            .Use(MessageTracing.Producer).UseProduceInterceptors());
        services.AddEasyNetQ(sp => sp.GetRequiredService<IOptions<EventBusOptions>>().Value.Connection());
        services.Replace(ServiceDescriptor.Singleton<IConventions, EventBusConventions>());
        return services;
    }

    /// <summary>注册异步消费者。每次投递尝试独占一个异步作用域。订阅标识和最终队列名必须唯一。</summary>
    public static IServiceCollection AddZStackConsumer<TMessage, TConsumer>(this IServiceCollection services,
        string subscriptionId, string topic = "#", string? queueName = null)
        where TMessage : class
        where TConsumer : class, IConsumeAsync<TMessage> =>
        Register<TMessage, TConsumer>(services, subscriptionId, topic, queueName,
            static (sp, value, token) => sp.GetRequiredService<TConsumer>().ConsumeAsync((TMessage)value, token));

    /// <summary>显式注册 EasyNetQ 同步消费者。处理器应及时响应取消。</summary>
    public static IServiceCollection AddZStackSyncConsumer<TMessage, TConsumer>(this IServiceCollection services,
        string subscriptionId, string topic = "#", string? queueName = null)
        where TMessage : class
        where TConsumer : class, IConsume<TMessage> =>
        Register<TMessage, TConsumer>(services, subscriptionId, topic, queueName, static (sp, value, token) =>
        {
            sp.GetRequiredService<TConsumer>().Consume((TMessage)value, token);
            return Task.CompletedTask;
        });

    private static IServiceCollection Register<TMessage, TConsumer>(IServiceCollection services, string subscriptionId,
        string topic, string? queueName, Func<IServiceProvider, object, CancellationToken, Task> invoke)
        where TConsumer : class
    {
        RequireBus(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(subscriptionId);
        ArgumentNullException.ThrowIfNull(topic);
        if (!Names.Valid(subscriptionId, allowReserved: true) || !Names.Topic(topic) ||
            queueName is not null && !Names.Valid(queueName))
        {
            throw new ArgumentException("EventBus 的订阅标识、主题或队列名称无效。");
        }

        if (typeof(TMessage).IsAbstract || typeof(TConsumer).IsAbstract || typeof(TMessage) == typeof(Error))
        {
            throw new ArgumentException("请指定具体消息和处理器类型。Error 需使用 AddZStackErrorHandler 注册。");
        }

        if (services.Any(d => d.ImplementationInstance is Subscription s && s.Id == subscriptionId))
        {
            throw new InvalidOperationException($"EventBus 订阅标识重复，{subscriptionId}。");
        }

        if (services.Any(d => !d.IsKeyedService && d.ServiceType == typeof(TConsumer) &&
                              d.Lifetime == ServiceLifetime.Singleton))
        {
            throw new InvalidOperationException("EventBus 消费者不能使用单例生命周期。");
        }

        services.TryAddScoped<TConsumer>();
        services.AddSingleton(new Subscription(typeof(TMessage), typeof(TConsumer), subscriptionId, topic, queueName, invoke));
        services.AddHostedService<SubscriptionHost>();
        return services;
    }

    /// <summary>显式启用错误队列消费。不同处理器按注册顺序执行，同一类型只注册一次。</summary>
    public static IServiceCollection AddZStackErrorHandler<THandler>(this IServiceCollection services)
        where THandler : class, IEventBusErrorHandler
    {
        RequireBus(services);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IEventBusErrorHandler, THandler>());
        services.AddHostedService<SubscriptionHost>();
        return services;
    }

    /// <summary>追加一个错误处理委托。委托会跨消息复用，请勿捕获短生命周期服务。</summary>
    public static IServiceCollection AddZStackErrorHandler(this IServiceCollection services,
        Func<Error, CancellationToken, Task> handler)
    {
        RequireBus(services);
        ArgumentNullException.ThrowIfNull(handler);
        services.AddScoped<IEventBusErrorHandler>(_ => new Callback(handler));
        services.AddHostedService<SubscriptionHost>();
        return services;
    }

    private sealed class Callback(Func<Error, CancellationToken, Task> action) : IEventBusErrorHandler
    {
        public Task HandleAsync(Error error, CancellationToken cancellationToken) => action(error, cancellationToken);
    }

    private static void RequireBus(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => d.ServiceType == typeof(EventBusSetup)))
        {
            throw new InvalidOperationException("注册消费者前请先调用 AddZStackEasyNetQ。");
        }
    }
}

/// <summary>处理错误队列中的 EasyNetQ 消息。原始消息可能包含业务敏感数据。</summary>
public interface IEventBusErrorHandler
{
    /// <summary>成功返回即表示当前处理器完成。发生异常时按投递策略重试。</summary>
    Task HandleAsync(Error error, CancellationToken cancellationToken);
}

internal sealed record Subscription(Type MessageType, Type ConsumerType, string Id, string Topic,
    string? QueueName, Func<IServiceProvider, object, CancellationToken, Task> Invoke);
