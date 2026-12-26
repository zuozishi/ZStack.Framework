using System.Collections.Concurrent;
using Hangfire;
using Hangfire.InMemory;
using Hangfire.Server;
using Hangfire.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ZStack.Hangfire.Tests;

public sealed class ExecutionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Registration_does_not_construct_jobs_or_start_a_worker()
    {
        var builder = CreateHost();
        builder.Services.AddZStackRecurringJob<ProbeJob>("zstack-template-heartbeat", "*/5 * * * *",
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Hong_Kong"), "jobs");
        using var host = builder.Build();
        await host.StartAsync(Token);
        var storage = host.Services.GetRequiredService<JobStorage>();
        using var connection = storage.GetConnection();
        var item = Assert.Single(connection.GetRecurringJobs());
        Assert.Equal("zstack-template-heartbeat", item.Id);
        Assert.Equal("*/5 * * * *", item.Cron);
        Assert.Equal("Asia/Hong_Kong", item.TimeZoneId);
        Assert.Equal("jobs", item.Job.Queue);
        Assert.Equal(typeof(ProbeJob), item.Job.Type);
        Assert.Equal(nameof(ProbeJob.RunAsync), item.Job.Method.Name);
        Assert.Empty(storage.GetMonitoringApi().Servers());
        Assert.Equal(0, host.Services.GetRequiredService<Log>().Created);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task Client_only_enqueues_without_starting_or_creating_jobs()
    {
        var builder = CreateHost();
        using var host = builder.Build();
        await host.StartAsync(Token);
        var client = host.Services.GetRequiredService<IBackgroundJobClient>();
        var storage = host.Services.GetRequiredService<JobStorage>();
        using var connection = storage.GetConnection();
        var id = client.EnqueueJob<ProbeJob>()!;
        Assert.Equal("Enqueued", connection.GetStateData(id).Name);
        Assert.Equal(1, storage.GetMonitoringApi().EnqueuedCount("default"));
        Assert.Empty(storage.GetMonitoringApi().Servers());
        Assert.Empty(connection.GetRecurringJobs());
        Assert.Equal(0, host.Services.GetRequiredService<Log>().Created);
        Assert.Throws<ArgumentException>(() => client.EnqueueJob<ProbeJob>("Illegal"));
        Assert.Throws<ArgumentOutOfRangeException>(() => client.ScheduleJob<ProbeJob>(TimeSpan.FromSeconds(-1)));
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task Immediate_delayed_and_recurring_runs_use_fresh_scopes_and_injected_context()
    {
        var builder = CreateHost();
        builder.Services.AddZStackHangfireServer().AddZStackHangfireServer()
            .AddZStackRecurringJob<ProbeJob>("one", "0 0 1 1 *", TimeZoneInfo.Utc, "jobs");
        using var host = builder.Build();
        await host.StartAsync(Token);
        var log = host.Services.GetRequiredService<Log>();
        var client = host.Services.GetRequiredService<IBackgroundJobClient>();
        var manager = host.Services.GetRequiredService<IRecurringJobManagerV2>();
        var storage = manager.Storage;
        using var connection = storage.GetConnection();
        var immediate = client.EnqueueJob<ProbeJob>("jobs")!;
        var delayed = client.ScheduleJob<ProbeJob>(TimeSpan.FromSeconds(2), "jobs")!;
        Assert.Equal("Scheduled", connection.GetStateData(delayed).Name);
        var recurring = manager.TriggerJob("one");
        foreach (var id in new[] { immediate, delayed, recurring })
        {
            await WaitForState(storage, id, "Succeeded");
            var run = Assert.Single(log.Runs, r => r.JobId == id);
            Assert.True(run.CanCancel);
            Assert.Same(storage, run.Storage);
            Assert.Contains(run.ScopeId, log.Disposed);
        }
        Assert.Equal(3, log.Created);
        Assert.Equal(3, log.Runs.Select(run => run.ScopeId).Distinct().Count());
        Assert.Equal(3, log.Disposed.Count);
        Assert.Single(storage.GetMonitoringApi().Servers());
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task Concurrent_hosts_keep_storage_scopes_and_retry_filters_separate()
    {
        var first = CreateHost(1);
        var second = CreateHost(0);
        first.Services.AddZStackJob<ProbeJob>().AddZStackHangfireServer();
        second.Services.AddZStackJob<ProbeJob>().AddZStackHangfireServer();
        using var a = first.Build();
        using var b = second.Build();
        var left = a.Services.GetRequiredService<Log>();
        var right = b.Services.GetRequiredService<Log>();
        left.FailFirst = right.FailFirst = true;
        await Task.WhenAll(a.StartAsync(Token), b.StartAsync(Token));
        var ca = a.Services.GetRequiredService<IBackgroundJobClientV2>();
        var cb = b.Services.GetRequiredService<IBackgroundJobClientV2>();
        Assert.NotSame(ca.Storage, cb.Storage);
        var ia = ca.EnqueueJob<ProbeJob>("jobs")!;
        var ib = cb.EnqueueJob<ProbeJob>("jobs")!;
        await WaitForState(ca.Storage, ia, "Succeeded");
        await WaitForState(cb.Storage, ib, "Failed");
        Assert.Equal(2, left.Runs.Count);
        Assert.Equal(2, left.Disposed.Distinct().Count());
        Assert.All(left.Runs, run => Assert.Same(ca.Storage, run.Storage));
        Assert.Same(cb.Storage, Assert.Single(right.Runs).Storage);
        Assert.Single(right.Disposed);
        await a.StopAsync(Token);
        await WaitForState(cb.Storage, cb.EnqueueJob<ProbeJob>("jobs")!, "Succeeded");
        Assert.Equal(2, right.Created);
        await b.StopAsync(Token);
    }

    [Fact]
    public async Task Missing_handler_fails_the_job_without_constructing_an_unregistered_type()
    {
        var builder = CreateHost();
        builder.Services.AddZStackHangfireServer();
        using var host = builder.Build();
        await host.StartAsync(Token);
        var client = host.Services.GetRequiredService<IBackgroundJobClientV2>();
        var id = client.EnqueueJob<ProbeJob>("jobs")!;
        await WaitForState(client.Storage, id, "Failed");
        using var connection = client.Storage.GetConnection();
        Assert.Contains(nameof(ProbeJob), connection.GetStateData(id).Data["ExceptionDetails"]);
        Assert.Equal(0, host.Services.GetRequiredService<Log>().Created);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task Shutdown_cancels_the_running_job_and_disposes_async_dependencies()
    {
        var builder = CreateHost();
        builder.Services.AddZStackJob<ProbeJob>().AddZStackHangfireServer();
        using var host = builder.Build();
        var log = host.Services.GetRequiredService<Log>();
        log.Block = true;
        await host.StartAsync(Token);
        host.Services.GetRequiredService<IBackgroundJobClient>().EnqueueJob<ProbeJob>("jobs");
        await log.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        await host.StopAsync(Token).WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.True(log.Cancelled);
        Assert.Equal(Assert.Single(log.Runs).ScopeId, Assert.Single(log.Disposed));
    }

    private static HostApplicationBuilder CreateHost(int retries = 0)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<Log>();
        builder.Services.AddScoped<JobScope>();
        builder.Services.AddZStackHangfire(_ => new InMemoryStorage());
        builder.Services.Configure<HangfireOptions>(o =>
        {
            o.Server.WorkerCount = 1;
            o.Server.Queues = ["jobs"];
            o.Server.SchedulePollingInterval = TimeSpan.FromMilliseconds(100);
            o.Server.ShutdownTimeout = TimeSpan.FromSeconds(4);
            o.RetryAttempts = retries;
            if (retries > 0)
            {
                o.RetryDelaysInSeconds = [1];
            }
        });
        return builder;
    }

    private static async Task WaitForState(JobStorage storage, string id, string expected)
    {
        using var connection = storage.GetConnection();
        var until = DateTime.UtcNow.AddSeconds(15);
        while (connection.GetStateData(id)?.Name != expected && DateTime.UtcNow < until)
        {
            await Task.Delay(50, Token);
        }
        var state = connection.GetStateData(id);
        Assert.True(state.Name == expected, $"{id} expected {expected}, got {state.Name} {state.Reason}");
    }

    public sealed class Log
    {
        public int Created;
        public bool FailFirst, Block, Cancelled;
        public ConcurrentQueue<(string JobId, int ScopeId, bool CanCancel, JobStorage Storage)> Runs { get; } = new();
        public ConcurrentQueue<int> Disposed { get; } = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class JobScope(Log log) : IAsyncDisposable
    {
        public int Id { get; } = Interlocked.Increment(ref log.Created);
        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            log.Disposed.Enqueue(Id);
        }
    }

    public sealed class ProbeJob(Log log, JobScope scope) : IHangfireJob
    {
        public async Task RunAsync(PerformContext context, CancellationToken cancellationToken)
        {
            log.Runs.Enqueue((context.BackgroundJob.Id, scope.Id, cancellationToken.CanBeCanceled, context.Storage));
            if (log.FailFirst && scope.Id == 1)
            {
                throw new InvalidOperationException("first attempt");
            }

            if (log.Block)
            {
                log.Entered.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                finally
                {
                    log.Cancelled = cancellationToken.IsCancellationRequested;
                }
            }
        }
    }
}
