using System.Collections.Concurrent;
using System.Globalization;
using Hangfire;
using Hangfire.Common;
using Hangfire.Console;
using Hangfire.Console.Extensions;
using Hangfire.Console.Monitoring;
using Hangfire.PostgreSql;
using Hangfire.PostgreSql.Factories;
using Hangfire.Redis.StackExchange;
using Hangfire.Server;
using Hangfire.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using StackExchange.Redis;
using ZStack.Hangfire.Console;

namespace ZStack.Hangfire.IntegrationTests;

public sealed class StorageTests
{
    private const string RedisPort = "ZSTACK_TEST_HANGFIRE_REDIS_PORT";
    private const string PostgresPort = "ZSTACK_TEST_HANGFIRE_POSTGRES_PORT";
    private const string PostgresPassword = "ZSTACK_TEST_HANGFIRE_POSTGRES_PASSWORD";
    private const string Database = "zstack_test_hangfire";
    private const string JobId = "zstack-template-heartbeat";

    public static TheoryData<string> Cases()
    {
        var cases = new TheoryData<string> { "requires-isolated-storage" };
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RedisPort)))
        {
            cases.Add("redis-reopen");
        }
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresPort)))
        {
            cases.Add("postgres-reopen");
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Verify(string scenario)
    {
        if (scenario == "requires-isolated-storage")
        {
            Assert.Throws<InvalidOperationException>(() => Port(null));
            Assert.Throws<InvalidOperationException>(() => Port("remote:6379"));
            Assert.Throws<InvalidOperationException>(() => Port("0"));
            Assert.Throws<InvalidOperationException>(() => Postgres(5432, null, "test"));
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var prefix = "zstack_test_" + Guid.NewGuid().ToString("N");
        string now, later;
        var publisher = CreateBuilder(scenario, prefix);
        publisher.Services.AddZStackRecurringJob<Heartbeat>(JobId, "0 0 1 1 *", TimeZoneInfo.Utc, "jobs");
        using (var sender = publisher.Build())
        {
            await sender.StartAsync(token);
            var client = sender.Services.GetRequiredService<IBackgroundJobClient>();
            now = client.EnqueueJob<Heartbeat>("jobs")!;
            later = client.ScheduleJob<Heartbeat>(TimeSpan.FromSeconds(1), "jobs")!;
            await sender.StopAsync(token);
        }

        // 先关闭登记端并释放连接，再由只运行服务器的另一个宿主重新加载持久化定义。
        var consumer = CreateBuilder(scenario, prefix);
        consumer.Services.AddSingleton<ConcurrentQueue<string>>();
        consumer.Services.AddZStackHangfireConsole().AddZStackJob<Heartbeat>().AddZStackHangfireServer();
        using var worker = consumer.Build();
        await worker.StartAsync(token);
        try
        {
            var manager = worker.Services.GetRequiredService<IRecurringJobManagerV2>();
            using var connection = manager.Storage.GetConnection();
            var definition = Assert.Single(connection.GetRecurringJobs());
            Assert.Equal(JobId, definition.Id);
            Assert.Equal("jobs", definition.Job.Queue);
            Assert.Equal(typeof(Heartbeat), definition.Job.Type);
            var triggered = manager.TriggerJob(JobId);
            var expected = new[] { now, later, triggered };
            foreach (var id in expected)
            {
                while (connection.GetStateData(id)?.Name != "Succeeded")
                {
                    await Task.Delay(100, token);
                }
                var state = manager.Storage.GetMonitoringApi().JobDetails(id).History.Single(s => s.StateName == "Processing");
                var startedAt = JobHelper.DeserializeDateTime(state.Data["StartedAt"]);
                var lines = manager.Storage.GetConsoleApi().GetLines(id, startedAt, LineType.ProgressBar);
                var bar = Assert.IsType<ProgressBarDto>(Assert.Single(lines));
                Assert.Equal("heartbeat", bar.Name);
                Assert.Equal(100, bar.Progress);
            }
            var received = worker.Services.GetRequiredService<ConcurrentQueue<string>>();
            Assert.Equal(expected.Order(), received.Order());
        }
        finally
        {
            await worker.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    private static HostApplicationBuilder CreateBuilder(string scenario, string prefix)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        if (scenario == "redis-reopen")
        {
            var port = Port(Environment.GetEnvironmentVariable(RedisPort));
            builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(
                new ConfigurationOptions { EndPoints = { { "127.0.0.1", port } }, DefaultDatabase = 13 }));
            builder.Services.AddZStackHangfire(sp => new RedisStorage(sp.GetRequiredService<IConnectionMultiplexer>(),
                new RedisStorageOptions { Db = 13, Prefix = prefix + ":" }));
        }
        else
        {
            var port = Port(Environment.GetEnvironmentVariable(PostgresPort));
            builder.Services.AddZStackHangfire(_ =>
                Postgres(port, Environment.GetEnvironmentVariable(PostgresPassword), prefix));
        }

        builder.Services.Configure<HangfireOptions>(o =>
        {
            o.RetryAttempts = 0;
            o.Server.WorkerCount = 1;
            o.Server.Queues = ["jobs"];
            o.Server.SchedulePollingInterval = TimeSpan.FromMilliseconds(250);
        });
        return builder;
    }

    private static int Port(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= 65535
            ? port : throw new InvalidOperationException("联调需要专用的本机测试实例端口。");

    private static PostgreSqlStorage Postgres(int port, string? password, string schema)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException($"联调需要提供 {PostgresPassword}。");
        }

        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = port,
            Username = Database,
            Database = Database,
            Password = password,
            Pooling = false
        };
        var options = new PostgreSqlStorageOptions
        {
            SchemaName = schema,
            PrepareSchemaIfNecessary = true,
            QueuePollInterval = TimeSpan.FromSeconds(1),
            EnableLongPolling = false
        };
        return new PostgreSqlStorage(new NpgsqlConnectionFactory(connection.ConnectionString, options), options);
    }

    public sealed class Heartbeat(ConcurrentQueue<string> received, IProgressBarFactory progressBars) : IHangfireJob
    {
        public Task RunAsync(PerformContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var progress = progressBars.Create("heartbeat");
            received.Enqueue(context.BackgroundJob.Id);
            progress.SetValue(100);
            return Task.CompletedTask;
        }
    }
}
