using Hangfire;
using Hangfire.Common;
using Hangfire.Console;
using Hangfire.Console.Extensions;
using Hangfire.Console.Monitoring;
using Hangfire.InMemory;
using Hangfire.Server;
using Hangfire.Storage.Monitoring;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ZStack.Hangfire.Console;

namespace ZStack.Hangfire.Tests;

public sealed class ProgressTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Registration_is_explicit_idempotent_and_requires_a_job_scope()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() => services.AddZStackHangfireConsole());
        services.AddZStackHangfire(_ => new InMemoryStorage());
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IProgressBarFactory));
        services.AddZStackHangfireConsole().AddZStackHangfireConsole();
        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IProgressBarFactory));
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IProgressBarFactory>());
    }

    [Theory]
    [InlineData("PollInterval", "99")]
    [InlineData("ExpireIn", "00:00:59")]
    [InlineData("FollowJobRetentionPolicy", "invalid-value")]
    [InlineData("BackgroundColor", "#123456;")]
    [InlineData("TimestampColor", "#123")]
    [InlineData("TextColor", "bad")]
    [InlineData("WrongOption", "invalid-value")]
    public async Task Invalid_console_configuration_is_rejected(string field, string value)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Configuration["Hangfire:Console:" + field] = value;
        var connected = false;
        builder.Services.AddZStackHangfire(_ =>
        {
            connected = true;
            return new InMemoryStorage();
        }, builder.Configuration.GetSection("Hangfire")).AddZStackHangfireConsole().AddZStackHangfireServer();
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(Token));
        Assert.DoesNotContain("invalid-value", error.ToString());
        Assert.False(connected);
    }

    [Fact]
    public async Task Two_hosts_keep_options_and_live_progress_separate_even_for_the_same_job_id()
    {
        var before = GlobalJobFilters.Filters.Select(f => f.Instance).ToArray();
        using var first = CreateWorker("first", 250);
        using var second = CreateWorker("second", 750);
        await Task.WhenAll(first.StartAsync(Token), second.StartAsync(Token));
        var a = first.Services.GetRequiredService<Trace>();
        var b = second.Services.GetRequiredService<Trace>();
        var left = first.Services.GetRequiredService<IBackgroundJobClientV2>();
        var right = second.Services.GetRequiredService<IBackgroundJobClientV2>();
        var firstId = left.EnqueueJob<CountJob>()!;
        var secondId = right.EnqueueJob<CountJob>()!;
        try
        {
            await Task.WhenAll(a.Updated.Task, b.Updated.Task).WaitAsync(TimeSpan.FromSeconds(12), Token);
            Assert.Equal(firstId, secondId);
            Assert.Equal(250, first.Services.GetRequiredService<IOptions<ConsoleOptions>>().Value.PollInterval);
            Assert.Equal(750, second.Services.GetRequiredService<IOptions<ConsoleOptions>>().Value.PollInterval);
            AssertProgress(left.Storage, firstId, "first", 30);
            AssertProgress(right.Storage, secondId, "second", 70);
            Assert.Equal(before, GlobalJobFilters.Filters.Select(f => f.Instance));
        }
        finally
        {
            a.Release.TrySetResult();
            b.Release.TrySetResult();
        }

        await WaitForSuccess(left.Storage, firstId);
        await WaitForSuccess(right.Storage, secondId);
        AssertProgress(left.Storage, firstId, "first", 100);
        AssertProgress(right.Storage, secondId, "second", 100);
        await Task.WhenAll(first.StopAsync(Token), second.StopAsync(Token));
    }

    [Fact]
    public async Task Each_retry_starts_with_a_new_factory_and_its_own_console()
    {
        using var host = CreateWorker("retry", 300);
        await host.StartAsync(Token);
        var client = host.Services.GetRequiredService<IBackgroundJobClientV2>();
        var id = client.EnqueueJob<CountJob>()!;
        await WaitForSuccess(client.Storage, id);
        var attempts = Attempts(client.Storage, id).ToArray();
        Assert.Equal(2, attempts.Length);
        var values = attempts.Select(state => Bars(client.Storage, id, state).Single(b => b.Name == "retry").Progress);
        Assert.Equal([100d, 15d], values);
        var trace = host.Services.GetRequiredService<Trace>();
        Assert.Equal(2, trace.Factories.Distinct().Count());
        await host.StopAsync(Token);
    }

    private static IHost CreateWorker(string name, int interval)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        var section = builder.Configuration.GetSection("Hangfire");
        section["Console:PollInterval"] = interval.ToString();
        section["Console:FollowJobRetentionPolicy"] = (name != "second").ToString();
        section["Console:ExpireIn"] = "00:10:00";
        section["Server:WorkerCount"] = "1";
        section["Server:SchedulePollingInterval"] = "00:00:00.1";
        section["RetryAttempts"] = "1";
        section["RetryDelaysInSeconds:0"] = "1";
        builder.Services.AddSingleton(new Trace(name));
        builder.Services.AddZStackHangfire(_ => new InMemoryStorage(), section)
            .AddZStackHangfireConsole().AddZStackJob<CountJob>().AddZStackHangfireServer();
        return builder.Build();
    }

    private static IEnumerable<StateHistoryDto> Attempts(JobStorage storage, string id) =>
        storage.GetMonitoringApi().JobDetails(id).History.Where(s => s.StateName == "Processing");

    private static IEnumerable<ProgressBarDto> Bars(JobStorage storage, string id, StateHistoryDto state) =>
        storage.GetConsoleApi().GetLines(id, JobHelper.DeserializeDateTime(state.Data["StartedAt"]), LineType.ProgressBar)
            .OfType<ProgressBarDto>();

    private static void AssertProgress(JobStorage storage, string id, string name, double value)
    {
        var bars = Bars(storage, id, Assert.Single(Attempts(storage, id))).ToArray();
        Assert.Equal(2, bars.Length);
        Assert.Equal(value, bars.Single(b => b.Name == name).Progress);
        Assert.Equal(12.5, bars.Single(b => b.Name == "native").Progress);
    }

    private static async Task WaitForSuccess(JobStorage storage, string id)
    {
        using var connection = storage.GetConnection();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (connection.GetStateData(id)?.Name != "Succeeded")
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    public sealed class Trace(string name)
    {
        public string Name { get; } = name;
        public List<IProgressBarFactory> Factories { get; } = [];
        public TaskCompletionSource Updated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class CountJob(Trace trace, IProgressBarFactory bars, PerformContext injected) : IHangfireJob
    {
        public async Task RunAsync(PerformContext context, CancellationToken cancellationToken)
        {
            if (context != injected)
            {
                throw new InvalidOperationException("作业上下文不一致。");
            }
            trace.Factories.Add(bars);
            var bar = bars.Create(trace.Name);
            await Task.Yield();
            if (trace.Name == "retry")
            {
                if (trace.Factories.Count == 1)
                {
                    bar.SetValue(15);
                    throw new InvalidOperationException("retry");
                }
            }
            else
            {
                bar.SetValue(trace.Name == "first" ? 30 : 70);
                var native = context.WriteProgressBar("native", digits: 1);
                native.SetValue(12.5);
                trace.Updated.TrySetResult();
                await trace.Release.Task.WaitAsync(cancellationToken);
            }
            bar.SetValue(100);
        }
    }
}
