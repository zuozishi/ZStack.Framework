using System.Collections.Concurrent;
using EasyNetQ;
using EasyNetQ.AutoSubscribe;
using EasyNetQ.Consumer;
using EasyNetQ.SystemMessages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ZStack.Messaging.EasyNetQ.Tests;

public sealed class DeliveryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class LogCapture : ILogger
    {
        public ConcurrentQueue<string> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
            Func<TState, Exception?, string> formatter) => Entries.Enqueue(formatter(state, error) + error);
    }

    private sealed class Fixture : IDisposable
    {
        public IHost Host { get; }
        public Task Ready { get; init; } = Task.CompletedTask;
        public Probe Probe => Host.Services.GetRequiredService<Probe>();
        public LogCapture Logs { get; } = new();
        public List<(string Target, Error Message)> Errors { get; } = [];
        public Func<CancellationToken, Task>? AfterTransfer { get; set; }
        public CancellationTokenSource Stopping { get; } = CancellationTokenSource.CreateLinkedTokenSource(Token);

        public Fixture(Action<HostApplicationBuilder>? configure = null)
        {
            var builder = BusFixture.Builder();
            if (configure is null)
            {
                builder.Services.AddZStackConsumer<Payload, Handler>("jobs");
            }
            else
            {
                configure(builder);
            }
            Host = builder.Build();
        }

        public async Task<AckStrategyAsync> Deliver(object message, bool errors = false, bool malformed = false)
        {
            var sp = Host.Services;
            var options = sp.GetRequiredService<IOptions<EventBusOptions>>().Value;
            var plan = Route.Plan(sp.GetServices<Subscription>(), sp.GetRequiredService<IConventions>(), options, errors);
            var route = plan.Single();
            var processor = new DeliveryProcessor(sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ISerializer>(), sp.GetRequiredService<ITypeNameSerializer>(),
                sp.GetRequiredService<IErrorMessageSerializer>(), options, async (target, error, ct) =>
                {
                    Errors.Add((target, error));
                    if (AfterTransfer is not null)
                    {
                        await AfterTransfer.Invoke(ct);
                    }
                }, Logs);
            var handler = processor.Create(route, Stopping.Token, Ready);
            var serialization = sp.GetRequiredService<IMessageSerializationStrategy>();
            using var data = serialization.SerializeMessage(message switch
            {
                Payload value => new Message<Payload>(value),
                Error value => new Message<Error>(value),
                _ => throw new ArgumentException(nameof(message))
            });
            var info = new MessageReceivedInfo("tag", 1, false, "source", "topic", route.Queue);
            var body = malformed ? "{"u8.ToArray() : data.Body;
            return await handler(body, data.Properties, info, Token);
        }

        public void Dispose()
        {
            Host.Dispose();
            Stopping.Dispose();
        }
    }

    [Fact]
    public async Task EveryAttemptHasAnIndependentScopeAndPayloadEvenWhenRetried()
    {
        using var fixture = new Fixture();
        fixture.Probe.Failures = 2;
        var result = await fixture.Deliver(new Payload { Text = "body-secret" });
        Assert.Equal(AckStrategies.AckAsync, result);
        Assert.Equal(3, fixture.Probe.Attempts.Distinct().Count());
        Assert.Equal(fixture.Probe.Attempts.ToArray(), fixture.Probe.Disposed.ToArray());
        Assert.Equal(["body-secret", "body-secret", "body-secret"], fixture.Probe.Seen);
        Assert.Empty(fixture.Errors);
    }

    [Fact]
    public async Task FailedDeliveryWaitsForConfirmedTransferAndRedactsLogs()
    {
        using var fixture = new Fixture();
        fixture.Probe.Failures = 10;
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirm = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.AfterTransfer = ct =>
        {
            sending.TrySetResult();
            return confirm.Task.WaitAsync(ct);
        };
        var result = fixture.Deliver(new Payload { Text = "body-secret" });
        await sending.Task.WaitAsync(TimeSpan.FromSeconds(4), Token);
        Assert.False(result.IsCompleted);
        Assert.Equal(3, fixture.Probe.Disposed.Count);
        confirm.SetResult();
        Assert.Equal(AckStrategies.AckAsync, await result);
        var (target, error) = Assert.Single(fixture.Errors);
        Assert.Equal("default:Default_Error_Queue", target);
        Assert.Equal(nameof(InvalidOperationException), error.Exception);
        Assert.Contains("body-secret", error.Message);
        Assert.NotEmpty(fixture.Logs.Entries);
        Assert.All(fixture.Logs.Entries, line => Assert.DoesNotContain("secret", line));
    }

    [Fact]
    public async Task FailedErrorPublishRequeuesTheOriginalDelivery()
    {
        using var fixture = new Fixture();
        fixture.Probe.Failures = 10;
        fixture.AfterTransfer = _ => throw new InvalidOperationException("broker-secret");
        Assert.Equal(AckStrategies.NackWithRequeueAsync, await fixture.Deliver(new Payload()));
        Assert.Single(fixture.Errors);
        Assert.All(fixture.Logs.Entries, line => Assert.DoesNotContain("secret", line));
    }

    [Fact]
    public async Task StopCancelsInFlightWorkAndDoesNotPublishAnError()
    {
        using var fixture = new Fixture();
        fixture.Probe.Block = true;
        var delivery = fixture.Deliver(new Payload());
        await fixture.Probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(4), Token);
        await fixture.Stopping.CancelAsync();
        Assert.Equal(AckStrategies.NackWithRequeueAsync, await delivery);
        Assert.True(fixture.Probe.Cancelled.Task.IsCompleted);
        Assert.Single(fixture.Probe.Disposed);
        Assert.Empty(fixture.Errors);
    }

    [Fact]
    public async Task PendingSubscriptionsHoldBackBusinessWorkAndCancellationReturnsDelivery()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new Fixture { Ready = ready.Task };
        var pending = fixture.Deliver(new Payload());
        Assert.False(pending.IsCompleted);
        Assert.Empty(fixture.Probe.Attempts);
        await fixture.Stopping.CancelAsync();
        Assert.Equal(AckStrategies.NackWithRequeueAsync, await pending);
        Assert.Empty(fixture.Probe.Attempts);
        Assert.Empty(fixture.Errors);
    }

    [Fact]
    public async Task StoppingAlreadyRequestedDoesNotResolveAConsumer()
    {
        using var fixture = new Fixture();
        await fixture.Stopping.CancelAsync();
        Assert.Equal(AckStrategies.NackWithRequeueAsync, await fixture.Deliver(new Payload()));
        Assert.Empty(fixture.Probe.Attempts);
        Assert.Empty(fixture.Errors);
    }

    [Fact]
    public async Task InvalidJsonIsQuarantinedWithoutHandlerSideEffects()
    {
        using var fixture = new Fixture();
        Assert.Equal(AckStrategies.AckAsync, await fixture.Deliver(new Payload(), malformed: true));
        Assert.Empty(fixture.Probe.Attempts);
        Assert.Equal("InvalidMessage", Assert.Single(fixture.Errors).Message.Exception);
    }

    [Fact]
    public async Task ErrorHandlersRunInOrderAndFinalFailureDoesNotLoop()
    {
        using var fixture = new Fixture(b =>
        {
            b.Configuration["EventBus:ErrorQueueName"] = "legacy";
            b.Configuration["EventBus:MaxRetries"] = "1";
            b.Services.AddZStackErrorHandler<FirstError>().AddZStackErrorHandler<FirstError>()
                .AddZStackErrorHandler<SecondError>();
        });
        fixture.Probe.FailErrors = true;
        var message = new Error("a", "source", "queue", "failure", "{}", DateTime.UtcNow, MessageProperties.Empty);
        Assert.Equal(AckStrategies.AckAsync, await fixture.Deliver(message, errors: true));
        Assert.Equal(["first", "second", "first", "second"], fixture.Probe.ErrorOrder);
        Assert.Equal("legacy:Failed", Assert.Single(fixture.Errors).Target);
    }

    [Fact]
    public async Task ErrorDelegateIsInvokedOnceWhenTheHandlerSucceeds()
    {
        var called = 0;
        using var fixture = new Fixture(b => b.Services.AddZStackErrorHandler((error, token) =>
        {
            Interlocked.Increment(ref called);
            return Task.CompletedTask;
        }));
        var message = new Error("a", "source", "queue", "failure", "{}", DateTime.UtcNow, MessageProperties.Empty);
        Assert.Equal(AckStrategies.AckAsync, await fixture.Deliver(message, errors: true));
        Assert.Equal(1, called);
        Assert.Empty(fixture.Errors);
    }

    [Fact]
    public async Task SynchronousConsumersAlsoUseScopedDependenciesAndExplicitQueues()
    {
        using var fixture = new Fixture(b => b.Services.AddZStackSyncConsumer<Payload, SyncHandler>(
            "sync", queueName: "legacy.orders"));
        var result = await fixture.Deliver(new Payload { Text = "sync" });
        Assert.Equal(AckStrategies.AckAsync, result);
        Assert.Equal("sync", Assert.Single(fixture.Probe.Seen));
        Assert.Single(fixture.Probe.Disposed);
    }

    private sealed class SyncHandler(Probe probe, Attempt attempt) : IConsume<Payload>
    {
        public void Consume(Payload message, CancellationToken cancellationToken)
        {
            probe.Attempts.Enqueue(attempt.Id);
            probe.Seen.Enqueue(message.Text);
        }
    }
}
