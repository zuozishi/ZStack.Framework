using EasyNetQ;
using EasyNetQ.Events;
using EasyNetQ.Producer;
using EasyNetQ.SystemMessages;
using EasyNetQ.Topology;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ZStack.Messaging.EasyNetQ.Tests;

public sealed class RabbitMqTests
{
    private const string PortVariable = "ZSTACK_TEST_RABBITMQ_PORT";
    private const string SubscriptionId = "Handler.Payload";

    public static TheoryData<string> Cases()
    {
        var cases = new TheoryData<string> { "requires-explicit-port" };
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PortVariable)))
        {
            cases.Add("rabbit-publication");
            cases.Add("rabbit-fanout");
            cases.Add("rabbit-unread-error");
            cases.Add("rabbit-ordered-errors");
            cases.Add("rabbit-failed-reader");
            cases.Add("rabbit-stop-redelivery");
            cases.Add("rabbit-invalid-message");
            cases.Add("rabbit-startup-rollback");
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Verify(string scenario)
    {
        if (scenario == "requires-explicit-port")
        {
            Assert.Throws<InvalidOperationException>(() => CreateBuilder("test", null));
            Assert.Throws<InvalidOperationException>(() => CreateBuilder("test", "localhost:5672"));
            return;
        }

        var prefix = "zstack_test_" + Guid.NewGuid().ToString("N");
        var port = Environment.GetEnvironmentVariable(PortVariable);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        using var publisher = CreateBuilder(prefix, port).Build();
        await publisher.StartAsync(ct);
        try
        {
            var sender = publisher.Services.GetRequiredService<IBus>();
            var config = CreateBuilder(prefix, port);
            var names = publisher.Services.GetRequiredService<IConventions>();
            var queue = names.QueueNamingConvention(typeof(Payload), SubscriptionId);
            var errors = names.ErrorQueueNamingConvention(default);
            config.Services.AddZStackConsumer<Payload, Handler>(SubscriptionId, topic: "order.*");
            switch (scenario)
            {
                case "rabbit-startup-rollback":
                    await StartupRollbackAsync(config, sender.Advanced, queue, ct);
                    break;
                case "rabbit-fanout":
                    await FanOutAsync(config, sender, queue, ct);
                    break;
                case "rabbit-stop-redelivery":
                    await RedeliverAsync(config, sender, prefix, port, errors, ct);
                    break;
                default:
                    await ProcessAsync(config, sender, scenario, queue, errors, ct);
                    break;
            }
        }
        finally
        {
            await publisher.StopAsync(ct);
        }
    }

    private static async Task StartupRollbackAsync(HostApplicationBuilder config, IAdvancedBus bus,
        string queue, CancellationToken ct)
    {
        // 预放一条积压消息。第二个订阅因参数冲突失败时，第一条消息仍须保留。
        await bus.QueueDeclareAsync(queue, q => q.AsDurable(true), ct);
        await bus.PublishAsync(Exchange.DefaultName, queue, true, true,
            new Message<Payload>(new Payload { Text = "before-start" }), ct);
        var conflicting = queue + ".existing";
        await bus.QueueDeclareAsync(conflicting, q => q.AsDurable(false), ct);
        config.Services.AddZStackConsumer<Payload, Handler>("other", queueName: conflicting);
        using var partial = config.Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() => partial.StartAsync(ct));
        await UntilAsync(async () =>
        {
            var stats = await bus.GetQueueStatsAsync(queue, ct);
            return stats.ConsumersCount == 0 && stats.MessagesCount == 1;
        }, ct);
        Assert.Empty(partial.Services.GetRequiredService<Probe>().Attempts);
    }

    private static async Task FanOutAsync(HostApplicationBuilder config, IBus sender, string queue, CancellationToken ct)
    {
        config.Services.AddZStackConsumer<Payload, Handler>("audit", "order.#", queueName: queue + ".audit");
        using var host = config.Build();
        var probe = host.Services.GetRequiredService<Probe>();
        await host.StartAsync(ct);
        try
        {
            Assert.Single(host.Services.GetServices<IHostedService>().OfType<SubscriptionHost>());
            await sender.PubSub.PublishAsync(new Payload { Text = "both" }, c => c.WithTopic("order.new"), ct);
            await UntilAsync(() => Task.FromResult(probe.Attempts.Count >= 2 &&
                probe.Attempts.All(probe.Disposed.Contains)), ct);
            Assert.Equal(2, probe.Attempts.Distinct().Count());
            Assert.Equal(["both", "both"], probe.Seen);
        }
        finally
        {
            await host.StopAsync(ct);
        }
    }

    private static async Task RedeliverAsync(HostApplicationBuilder config, IBus sender, string prefix, string? port,
        string errors, CancellationToken ct)
    {
        using var receiver = config.Build();
        var probe = receiver.Services.GetRequiredService<Probe>();
        probe.Block = true;
        await receiver.StartAsync(ct);
        try
        {
            await sender.PubSub.PublishAsync(new Payload { Text = "forwarded" }, c => c.WithTopic("order.new"), ct);
            await probe.Entered.Task.WaitAsync(ct);
        }
        finally
        {
            await receiver.StopAsync(ct);
        }

        await probe.Cancelled.Task.WaitAsync(ct);
        var next = CreateBuilder(prefix, port);
        next.Services.AddZStackConsumer<Payload, Handler>(SubscriptionId, topic: "order.*");
        using var replacement = next.Build();
        await replacement.StartAsync(ct);
        try
        {
            var replay = replacement.Services.GetRequiredService<Probe>();
            Assert.Equal("forwarded", await replay.Success.Task.WaitAsync(ct));
            Assert.Equal(0UL, (await sender.Advanced.GetQueueStatsAsync(errors, ct)).MessagesCount);
        }
        finally
        {
            await replacement.StopAsync(ct);
        }
    }

    private static async Task ProcessAsync(HostApplicationBuilder config, IBus sender, string scenario,
        string queue, string errors, CancellationToken ct)
    {
        if (scenario == "rabbit-unread-error")
        {
            config.Configuration["EventBus:PublisherConfirms"] = "false";
            config.Configuration["EventBus:MandatoryPublish"] = "false";
            config.Configuration["EventBus:PersistentMessages"] = "false";
        }

        if (scenario is "rabbit-ordered-errors" or "rabbit-failed-reader")
        {
            config.Services.AddZStackErrorHandler<FirstError>().AddZStackErrorHandler<SecondError>()
                .AddZStackErrorHandler<FirstError>();
        }

        using var receiver = config.Build();
        var probe = receiver.Services.GetRequiredService<Probe>();
        probe.Failures = scenario == "rabbit-publication" ? 2 : int.MaxValue;
        probe.FailErrors = scenario == "rabbit-failed-reader";
        var ack = new TaskCompletionSource<AckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = receiver.Services.GetRequiredService<IEventBus>().Subscribe<AckEvent>(e =>
        {
            if (e.ReceiveInfo.Queue == queue)
            {
                ack.TrySetResult(e.AckResult);
            }
            return Task.CompletedTask;
        });

        await receiver.StartAsync(ct);
        try
        {
            Assert.Equal(1UL, (await sender.Advanced.GetQueueStatsAsync(queue, ct)).ConsumersCount);
            if (scenario == "rabbit-invalid-message")
            {
                var properties = new MessageProperties { Type = "Unknown, NotLoaded" };
                await sender.Advanced.PublishAsync(Exchange.DefaultName, queue, true, true, properties,
                    "{}"u8.ToArray(), ct);
                var invalid = await ReadErrorAsync(sender.Advanced, errors, ct);
                Assert.Equal("InvalidMessage", invalid.Exception);
                Assert.Empty(probe.Attempts);
                return;
            }

            if (scenario == "rabbit-publication")
            {
                await Assert.ThrowsAsync<PublishReturnedException>(() => sender.PubSub.PublishAsync(
                    new Payload(), c => c.WithTopic("other.topic"), ct));
            }
            await sender.PubSub.PublishAsync(new Payload { Text = "forwarded" }, c => c.WithTopic("order.new"), ct);
            Assert.Equal(AckResult.Ack, await ack.Task.WaitAsync(ct));
            Assert.Equal(3, probe.Attempts.Count);
            Assert.Equal(3, probe.Attempts.Distinct().Count());
            Assert.All(probe.Attempts, id => Assert.Contains(id, probe.Disposed));
            Assert.All(probe.Seen, s => Assert.Equal("forwarded", s));

            switch (scenario)
            {
                case "rabbit-publication":
                    Assert.Equal("forwarded", await probe.Success.Task.WaitAsync(ct));
                    Assert.Equal(0UL, (await sender.Advanced.GetQueueStatsAsync(errors, ct)).MessagesCount);
                    break;
                case "rabbit-unread-error":
                    Assert.Equal(0UL, (await sender.Advanced.GetQueueStatsAsync(errors, ct)).ConsumersCount);
                    var error = await ReadErrorAsync(sender.Advanced, errors, ct);
                    Assert.Equal(queue, error.Queue);
                    Assert.Equal("order.new", error.RoutingKey);
                    Assert.Contains("forwarded", error.Message);
                    Assert.Equal(nameof(InvalidOperationException), error.Exception);
                    break;
                case "rabbit-ordered-errors":
                    var delivered = await probe.Error.Task.WaitAsync(ct);
                    Assert.Equal(queue, delivered.Queue);
                    Assert.Equal(["first", "second"], probe.ErrorOrder);
                    break;
                case "rabbit-failed-reader":
                    var rejected = await ReadErrorAsync(sender.Advanced, errors + ":Failed", ct);
                    Assert.Equal(errors, rejected.Queue);
                    Assert.Equal(["first", "second", "first", "second", "first", "second"], probe.ErrorOrder);
                    Assert.Equal(0UL, (await sender.Advanced.GetQueueStatsAsync(errors, ct)).MessagesCount);
                    break;
                default:
                    Assert.Fail("未知实库用例。");
                    break;
            }
        }
        finally
        {
            await receiver.StopAsync(ct);
        }
    }

    private static HostApplicationBuilder CreateBuilder(string prefix, string? port)
    {
        if (!ushort.TryParse(port, out var localPort) || localPort == 0)
        {
            throw new InvalidOperationException("RabbitMQ 测试只允许专用回环端口。");
        }
        var builder = BusFixture.Builder(prefix);
        var cfg = builder.Configuration.GetSection("EventBus");
        cfg["Hosts:0:Port"] = localPort.ToString();
        cfg["UserName"] = Environment.GetEnvironmentVariable("ZSTACK_TEST_RABBITMQ_USER");
        cfg["Password"] = Environment.GetEnvironmentVariable("ZSTACK_TEST_RABBITMQ_PASSWORD");
        cfg["VirtualHost"] = "zstack_test_bus";
        return builder;
    }

    private static async Task<Error> ReadErrorAsync(IAdvancedBus bus, string name, CancellationToken ct)
    {
        await UntilAsync(async () => (await bus.GetQueueStatsAsync(name, ct)).MessagesCount > 0, ct);
        var queue = await bus.QueueDeclareAsync(name, q => q.AsDurable(true), ct);
        await using var reader = bus.CreatePullingConsumer<Error>(queue, false);
        var result = await reader.PullAsync(ct);
        Assert.True(result.IsAvailable);
        Assert.Equal((byte)2, result.Message.Properties.DeliveryMode);
        await reader.AckAsync(result.ReceivedInfo.DeliveryTag, false, ct);
        return result.Message.Body;
    }

    private static async Task UntilAsync(Func<Task<bool>> predicate, CancellationToken ct)
    {
        while (!await predicate())
        {
            await Task.Delay(50, ct);
        }
    }
}
