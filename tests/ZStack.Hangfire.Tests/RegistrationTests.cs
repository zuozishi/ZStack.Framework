using Hangfire;
using Hangfire.InMemory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ZStack.Hangfire.Tests;

public sealed class RegistrationTests
{
    [Fact]
    public void Storage_is_explicit_and_unique_even_when_an_external_registration_is_added_later()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() => services.AddZStackHangfireServer());
        Assert.Throws<InvalidOperationException>(() => services.AddZStackJob<ExecutionTests.ProbeJob>());
        Assert.Throws<ArgumentNullException>(() => services.AddZStackHangfire(null!));
        services.AddZStackHangfire(_ => new InMemoryStorage());
        Assert.Throws<InvalidOperationException>(() => services.AddZStackHangfire(_ => new InMemoryStorage()));
        services.AddSingleton<JobStorage>(_ => new InMemoryStorage());
        using var provider = services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IBackgroundJobClient>());
    }

    [Fact]
    public void Singletons_and_non_concrete_jobs_are_rejected()
    {
        var services = new ServiceCollection().AddZStackHangfire(_ => new InMemoryStorage());
        services.AddSingleton<ExecutionTests.ProbeJob>();
        Assert.Throws<InvalidOperationException>(() => services.AddZStackJob<ExecutionTests.ProbeJob>());
        Assert.Throws<InvalidOperationException>(() => services.AddZStackJob<IHangfireJob>());
    }

    [Fact]
    public void Duplicate_recurring_id_is_rejected_before_connecting()
    {
        var services = new ServiceCollection().AddZStackHangfire(_ => throw new InvalidOperationException("storage"));
        services.AddZStackRecurringJob<ExecutionTests.ProbeJob>("heartbeat", "*/5 * * * *", TimeZoneInfo.Utc);
        var ex = Assert.Throws<InvalidOperationException>(() => services.AddZStackRecurringJob<ExecutionTests.ProbeJob>(
            "HEARTBEAT", "0 * * * *", TimeZoneInfo.Utc));
        Assert.Contains("HEARTBEAT", ex.Message);
        Assert.Single(services, d => d.ServiceType == typeof(ExecutionTests.ProbeJob));
    }

    [Theory]
    [InlineData(" ", "* * * * *", "jobs")]
    [InlineData("id ", "* * * * *", "jobs")]
    [InlineData("id", "invalid", "jobs")]
    [InlineData("id", "99 0 * * *", "jobs")]
    [InlineData("id", "* * * * *", "JOBS")]
    [InlineData("id", "* * * * *", "")]
    public void Invalid_definition_is_rejected(string jobId, string cron, string queue)
    {
        var services = new ServiceCollection().AddZStackHangfire(_ => new InMemoryStorage());
        Assert.ThrowsAny<ArgumentException>(() =>
            services.AddZStackRecurringJob<ExecutionTests.ProbeJob>(jobId, cron, TimeZoneInfo.Utc, queue));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(ExecutionTests.ProbeJob));
    }

    [Theory]
    [InlineData("Server", "secret-value")]
    [InlineData("Server:ServerName", " ")]
    [InlineData("Server:WorkerCount", "0")]
    [InlineData("Server:Queues", "jobs")]
    [InlineData("Server:HeartbeatInterval", "00:06:00")]
    [InlineData("Server:StopTimeout", "-00:00:01")]
    [InlineData("Server:ServerCheckInterval", "00:00:00")]
    [InlineData("Server:ServerTimeout", "00:00:01")]
    [InlineData("RetryDelaysInSeconds", "1,2")]
    [InlineData("Server:WorkerCount", "secret-value")]
    [InlineData("Server:Queues:0", "invalid.queue")]
    [InlineData("Server:SchedulePollingInterval", "00:00:00")]
    [InlineData("Server:CancellationCheckInterval", "-00:00:01")]
    [InlineData("Server:ShutdownTimeout", "00:00:00")]
    [InlineData("RetryAttempts", "-1")]
    [InlineData("RetryDelaysInSeconds:0", "-1")]
    [InlineData("RetryDelaysInSeconds:0", "1")]
    [InlineData("ConnectionString", "secret-value")]
    public async Task Invalid_configuration_fails_before_opening_storage_and_hides_values(string key, string value)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Configuration["Hangfire:" + key] = value;
        var connected = false;
        builder.Services.AddZStackHangfire(_ =>
        {
            connected = true;
            return new InMemoryStorage();
        }, builder.Configuration.GetSection("Hangfire")).AddZStackHangfireServer();
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken));
        Assert.DoesNotContain("secret-value", error.ToString());
        Assert.False(connected);
    }

    [Fact]
    public void Explicit_settings_do_not_merge_default_queue_or_create_multiple_storages()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Hangfire:Server:Queues:0"] = "jobs",
            ["Hangfire:Server:WorkerCount"] = "2",
            ["Hangfire:RetryAttempts"] = "1",
            ["Hangfire:RetryDelaysInSeconds:0"] = "3"
        }).Build();
        var calls = 0;
        var services = new ServiceCollection().AddZStackHangfire(_ =>
        {
            calls++;
            return new InMemoryStorage();
        }, config.GetSection("Hangfire"));
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<HangfireOptions>>().Value;
        Assert.Equal("jobs", Assert.Single(options.Server.Queues!));
        Assert.Equal(2, options.Server.WorkerCount);
        Assert.Equal(3, Assert.Single(options.RetryDelaysInSeconds!));
        Assert.Equal(0, calls);
        Assert.Same(provider.GetRequiredService<IBackgroundJobClientV2>().Storage,
            provider.GetRequiredService<IRecurringJobManagerV2>().Storage);
        Assert.Equal(1, calls);
    }
}
