using System.Collections.Concurrent;
using EasyNetQ;
using EasyNetQ.AutoSubscribe;
using EasyNetQ.SystemMessages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ZStack.Messaging.EasyNetQ.Tests;

internal static class BusFixture
{
    public static HostApplicationBuilder Builder(string? prefix = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        var config = builder.Configuration.GetSection("EventBus");
        config["Hosts:0:Host"] = "127.0.0.1";
        config["Hosts:0:Port"] = "1";
        config["UserName"] = "fixture";
        config["Password"] = "ignored-fixture-secret";
        config["RetryDelay"] = "00:00:00";
        if (prefix is not null)
        {
            config["Prefix"] = prefix;
        }
        builder.Services.AddSingleton<Probe>();
        builder.Services.AddScoped<Attempt>();
        builder.Services.AddZStackEasyNetQ(config);
        return builder;
    }
}

public sealed class Payload
{
    public string Text { get; set; } = "";
}

[Queue("ZStackTemplateEvents", "quorum")]
public sealed record LegacyEvent(string Message);

public sealed class Probe
{
    public int Failures { get; set; }
    public bool FailErrors { get; set; }
    public bool Block { get; set; }
    public ConcurrentQueue<Guid> Attempts { get; } = new();
    public ConcurrentQueue<Guid> Disposed { get; } = new();
    public ConcurrentQueue<string> Seen { get; } = new();
    public ConcurrentQueue<string> ErrorOrder { get; } = new();
    public TaskCompletionSource<string> Success { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<Error> Error { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed class Attempt(Probe probe) : IAsyncDisposable
{
    public Guid Id { get; } = Guid.NewGuid();

    public async ValueTask DisposeAsync()
    {
        await Task.Yield();
        probe.Disposed.Enqueue(Id);
    }
}

public sealed class Handler(Probe probe, Attempt attempt) : IConsumeAsync<Payload>
{
    public async Task ConsumeAsync(Payload message, CancellationToken cancellationToken)
    {
        probe.Attempts.Enqueue(attempt.Id);
        probe.Seen.Enqueue(message.Text);
        probe.Entered.TrySetResult();
        if (probe.Block)
        {
            using var callback = cancellationToken.Register(() => probe.Cancelled.TrySetResult());
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        if (probe.Attempts.Count <= probe.Failures)
        {
            message.Text = "mutated";
            throw new InvalidOperationException("handler-secret");
        }
        probe.Success.TrySetResult(message.Text);
    }
}

public sealed class FirstError(Probe probe) : IEventBusErrorHandler
{
    public Task HandleAsync(Error error, CancellationToken cancellationToken)
    {
        probe.ErrorOrder.Enqueue("first");
        return Task.CompletedTask;
    }
}

public sealed class SecondError(Probe probe) : IEventBusErrorHandler
{
    public Task HandleAsync(Error error, CancellationToken cancellationToken)
    {
        probe.ErrorOrder.Enqueue("second");
        probe.Error.TrySetResult(error);
        if (probe.FailErrors)
        {
            throw new InvalidOperationException("error-handler-secret");
        }
        return Task.CompletedTask;
    }
}
