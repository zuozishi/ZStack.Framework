using Hangfire;
using Hangfire.Common;
using Hangfire.Console;
using Hangfire.Console.Monitoring;
using Hangfire.InMemory;
using Hangfire.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using ZStack.Hangfire.Serilog;
using ZStack.Logging.Serilog;

namespace ZStack.Hangfire.IntegrationTests;

public sealed class SerilogTests
{
    [Fact]
    public void Storage_must_be_registered_first()
    {
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddZStackHangfireSerilog());
    }

    [Fact]
    public async Task Only_the_current_attempt_receives_messages_from_its_own_host()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var original = Log.Logger;
        using var first = Worker("one", LogEventLevel.Information);
        using var second = Worker("two", LogEventLevel.Warning);
        await Task.WhenAll(first.StartAsync(token), second.StartAsync(token));
        Assert.Same(original, Log.Logger);
        var a = first.Services.GetRequiredService<Probe>();
        var b = second.Services.GetRequiredService<Probe>();
        a.Other = second.Services.GetRequiredService<ILogger<LogJob>>();
        b.Other = first.Services.GetRequiredService<ILogger<LogJob>>();
        var left = first.Services.GetRequiredService<IBackgroundJobClientV2>();
        var right = second.Services.GetRequiredService<IBackgroundJobClientV2>();
        var id = left.EnqueueJob<LogJob>()!;
        Assert.Equal(id, right.EnqueueJob<LogJob>());
        await Task.WhenAll(a.Ready.Task, b.Ready.Task).WaitAsync(token);
        a.Other.LogWarning("outside");
        b.Other.LogWarning("outside");
        a.Go.SetResult();
        b.Go.SetResult();

        foreach (var client in new[] { left, right })
        {
            using var connection = client.Storage.GetConnection();
            while (connection.GetStateData(id)?.Name != "Succeeded")
            {
                await Task.Delay(50, token);
            }
        }

        foreach (var probe in new[] { a, b })
        {
            probe.Late.SetResult();
            await probe.After!.WaitAsync(token);
        }
        Assert.Equal(["[Information] one {value}", "[Warning] one 23"], Messages(left.Storage, id));
        Assert.Equal(["[Warning] two 23"], Messages(right.Storage, id));
        await Task.WhenAll(first.StopAsync(token), second.StopAsync(token));
    }

    [Fact]
    public async Task Failed_and_retried_attempts_keep_separate_logs()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Services.AddSingleton<Counter>();
        builder.Services.Configure<HangfireOptions>(o =>
        {
            o.RetryAttempts = 1;
            o.RetryDelaysInSeconds = [1];
            o.Server.SchedulePollingInterval = TimeSpan.FromMilliseconds(100);
            o.Server.WorkerCount = 1;
        });
        builder.Services.AddZStackHangfire(_ => new InMemoryStorage()).AddZStackHangfireSerilog()
            .AddZStackJob<RetryJob>().AddZStackHangfireServer();
        builder.Services.AddZStackSerilog(builder.Configuration, (sp, sinks) => sinks.ZStackHangfire(sp));
        using var host = builder.Build();
        await host.StartAsync(timeout.Token);
        var client = host.Services.GetRequiredService<IBackgroundJobClientV2>();
        var id = client.EnqueueJob<RetryJob>()!;
        using var connection = client.Storage.GetConnection();
        while (connection.GetStateData(id)?.Name != "Succeeded")
        {
            await Task.Delay(50, timeout.Token);
        }
        var logs = client.Storage.GetMonitoringApi().JobDetails(id).History
            .Where(s => s.StateName == "Processing")
            .Select(s => client.Storage.GetConsoleApi()
                .GetLines(id, JobHelper.DeserializeDateTime(s.Data["StartedAt"]), LineType.Text)
                .Cast<TextLineDto>().Single().Text).ToArray();
        Assert.Equal(["[Information] attempt 2 [REDACTED]", "[Information] attempt 1 [REDACTED]"], logs);
        await host.StopAsync(timeout.Token);
    }

    public sealed class Counter
    {
        public int Attempts;
    }

    public sealed class RetryJob(Counter counter, ILogger<RetryJob> log) : IHangfireJob
    {
        public Task RunAsync(PerformContext context, CancellationToken cancellationToken)
        {
            var attempt = Interlocked.Increment(ref counter.Attempts);
            log.LogInformation("attempt {Attempt} {Password:l}", attempt, "sample-private-password");
            return attempt == 1 ? throw new InvalidOperationException("retry") : Task.CompletedTask;
        }
    }

    private static string[] Messages(JobStorage storage, string id)
    {
        var state = storage.GetMonitoringApi().JobDetails(id).History.Single(s => s.StateName == "Processing");
        return storage.GetConsoleApi().GetLines(id, JobHelper.DeserializeDateTime(state.Data["StartedAt"]), LineType.Text)
            .Cast<TextLineDto>().Select(line => line.Text).ToArray();
    }

    private static IHost Worker(string name, LogEventLevel minimum)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Services.AddSingleton(new Probe(name));
        builder.Services.Configure<HangfireOptions>(o =>
        {
            o.RetryAttempts = 0;
            o.Server.WorkerCount = 1;
        });
        builder.Services.AddZStackHangfire(_ => new InMemoryStorage())
            .AddZStackHangfireSerilog().AddZStackHangfireSerilog()
            .AddZStackJob<LogJob>().AddZStackHangfireServer();
        builder.Services.AddSerilog((sp, log) => log.WriteTo.ZStackHangfire(sp, minimum), preserveStaticLogger: true);
        return builder.Build();
    }

    public sealed class Probe(string name)
    {
        public string Name => name;
        public ILogger<LogJob> Other { get; set; } = null!;
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Late { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task? After { get; set; }
    }

    public sealed class LogJob(Probe probe, ILogger<LogJob> logger, global::Serilog.ILogger direct) : IHangfireJob
    {
        public async Task RunAsync(PerformContext context, CancellationToken cancellationToken)
        {
            probe.Ready.SetResult();
            await probe.Go.Task.WaitAsync(cancellationToken);
            probe.Other.LogWarning("other host");
            logger.LogInformation("{Name:l} {{value}}", probe.Name);
            direct.ForContext("Private", "omit").Warning(new Exception("omit"), "{Name:l} {Number}", probe.Name, 23);
            probe.After = Task.Run(async () =>
            {
                await probe.Late.Task;
                logger.LogWarning("already finished");
            }, CancellationToken.None);
        }
    }
}
