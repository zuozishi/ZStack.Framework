using System.Collections.Concurrent;
using System.Globalization;
using Hangfire;
using Hangfire.Common;
using Hangfire.Console;
using Hangfire.Console.Extensions;
using Hangfire.Console.Monitoring;
using Hangfire.Server;
using Hangfire.Storage;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Microsoft.Extensions.Logging;
using Serilog;
using ZStack.Hangfire.PostgreSql;
using ZStack.Hangfire.Redis;
using ZStack.Hangfire.Serilog;
using ZStack.Hangfire.SqlServer;

namespace ZStack.Hangfire.IntegrationTests;

public sealed class StorageTests
{
    private const string RedisPort = "ZSTACK_TEST_HANGFIRE_REDIS_PORT";
    private const string PostgresPort = "ZSTACK_TEST_HANGFIRE_POSTGRES_PORT";
    private const string PostgresPassword = "ZSTACK_TEST_HANGFIRE_POSTGRES_PASSWORD";
    private const string SqlServerPort = "ZSTACK_TEST_HANGFIRE_SQLSERVER_PORT";
    private const string SqlServerPassword = "ZSTACK_TEST_HANGFIRE_SQLSERVER_PASSWORD";
    private const string SqlServerLocalDb = "ZSTACK_TEST_HANGFIRE_SQLSERVER_LOCALDB";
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
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerPort)) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerLocalDb)))
        {
            cases.Add("sqlserver-reopen");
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
            Assert.Throws<InvalidOperationException>(() => Postgres(5432, null));
            Assert.Throws<InvalidOperationException>(() => SqlServer("remote:1433", "test", null));
            Assert.Throws<InvalidOperationException>(() => SqlServer("1433", null, null));
            Assert.Throws<InvalidOperationException>(() => SqlServer(null, null, "MSSQLLocalDB"));
            Assert.Throws<InvalidOperationException>(() => SqlServer(null, null, @"ZStackHangfire_a\b"));
            Assert.Throws<InvalidOperationException>(() => SqlServer("1433", "test", "ZStackHangfire_a"));
            var tcp = SqlServer("1433", "test;Password=value", null);
            Assert.Equal("tcp:127.0.0.1,1433", tcp.DataSource);
            Assert.Equal(Database, tcp.InitialCatalog);
            Assert.Equal(Database, tcp.UserID);
            Assert.False(tcp.IntegratedSecurity);
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var prefix = "zstack_test_" + Guid.NewGuid().ToString("N");
        string now, later;
        var publisher = CreateBuilder(scenario, prefix, prepareSchema: true);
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
        var consumer = CreateBuilder(scenario, prefix, prepareSchema: false);
        consumer.Services.AddSingleton<ConcurrentQueue<string>>();
        consumer.Services.AddSerilog((sp, log) => log.WriteTo.ZStackHangfire(sp), preserveStaticLogger: true);
        consumer.Services.AddZStackHangfireSerilog().AddZStackJob<Heartbeat>().AddZStackHangfireServer();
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
                var log = manager.Storage.GetConsoleApi().GetLines(id, startedAt, LineType.Text);
                var text = Assert.IsType<TextLineDto>(Assert.Single(log));
                Assert.Equal($"[Information] heartbeat {id}", text.Text);
            }
            var received = worker.Services.GetRequiredService<ConcurrentQueue<string>>();
            Assert.Equal(expected.Order(), received.Order());
        }
        finally
        {
            await worker.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    private static HostApplicationBuilder CreateBuilder(string scenario, string prefix, bool prepareSchema)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        if (scenario == "redis-reopen")
        {
            var port = Port(Environment.GetEnvironmentVariable(RedisPort));
            builder.Services.AddZStackHangfireRedis($"127.0.0.1:{port},defaultDatabase=13",
                configure: options => options.Prefix = prefix + ":");
        }
        else if (scenario == "postgres-reopen")
        {
            var port = Port(Environment.GetEnvironmentVariable(PostgresPort));
            var connection = Postgres(port, Environment.GetEnvironmentVariable(PostgresPassword));
            builder.Services.AddZStackHangfirePostgreSql(connection, configure: options =>
            {
                options.SchemaName = prefix;
                options.PrepareSchemaIfNecessary = prepareSchema;
                options.QueuePollInterval = TimeSpan.FromSeconds(1);
                options.EnableLongPolling = false;
            });
        }
        else if (scenario == "sqlserver-reopen")
        {
            var connection = SqlServer(Environment.GetEnvironmentVariable(SqlServerPort),
                Environment.GetEnvironmentVariable(SqlServerPassword), Environment.GetEnvironmentVariable(SqlServerLocalDb));
            builder.Services.AddZStackHangfireSqlServer(connection.ConnectionString, configure: options =>
            {
                options.SchemaName = prefix;
                options.PrepareSchemaIfNecessary = prepareSchema;
            });
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(scenario));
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

    private static string Postgres(int port, string? password)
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
        return connection.ConnectionString;
    }

    private static SqlConnectionStringBuilder SqlServer(string? port, string? password, string? instance)
    {
        var connection = new SqlConnectionStringBuilder
        {
            InitialCatalog = Database,
            Pooling = false,
            ConnectTimeout = 5,
            TrustServerCertificate = true
        };
        if (!string.IsNullOrWhiteSpace(instance))
        {
            const string prefix = "ZStackHangfire_";
            if (!string.IsNullOrWhiteSpace(port) || !instance.StartsWith(prefix, StringComparison.Ordinal) ||
                instance.Length == prefix.Length || instance.Length > 64 ||
                instance[prefix.Length..].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            {
                throw new InvalidOperationException($"请单独指定 {SqlServerLocalDb}，使用 {prefix} 开头的专用 LocalDB 实例。");
            }
            connection.DataSource = $@"(localdb)\{instance}";
            connection.IntegratedSecurity = true;
        }
        else
        {
            connection.DataSource = $"tcp:127.0.0.1,{Port(port)}";
            connection.UserID = Database;
            connection.Password = !string.IsNullOrWhiteSpace(password) ? password :
                throw new InvalidOperationException($"联调需要提供 {SqlServerPassword}。");
        }
        return connection;
    }

    public sealed class Heartbeat(ConcurrentQueue<string> received, IProgressBarFactory progressBars,
        ILogger<Heartbeat> logger) : IHangfireJob
    {
        public Task RunAsync(PerformContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var progress = progressBars.Create("heartbeat");
            received.Enqueue(context.BackgroundJob.Id);
            logger.LogInformation("heartbeat {Id:l}", context.BackgroundJob.Id);
            progress.SetValue(100);
            return Task.CompletedTask;
        }
    }
}
