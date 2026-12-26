using System.Diagnostics;
using System.Net;
using System.Text;
using EasyNetQ;
using EasyNetQ.AutoSubscribe;
using EasyNetQ.Consumer;
using EasyNetQ.Producer;
using EasyNetQ.SystemMessages;
using Hangfire;
using Hangfire.InMemory;
using Hangfire.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Trace;
using ZStack.Hangfire;
using ZStack.Messaging.EasyNetQ;
using ZStack.OpenTelemetry.AspNetCore;
using ZStack.SqlSugar;

namespace ZStack.OpenTelemetry.Tests;

public sealed class WorkflowTests
{
    private const string PortVariable = "ZSTACK_TEST_RABBITMQ_PORT";

    public sealed record Order(string Value);

    public sealed class Handler(IBackgroundJobClient jobs) : IConsumeAsync<Order>
    {
        public Task ConsumeAsync(Order message, CancellationToken cancellationToken)
        {
            jobs.EnqueueJob<ReadJob>();
            return Task.CompletedTask;
        }
    }

    public sealed class ReadJob(ISqlSugarService sql) : IHangfireJob
    {
        public async Task RunAsync(PerformContext context, CancellationToken cancellationToken)
        {
            await Task.Yield();
            Assert.Equal(1, sql.Get().Ado.GetInt("select 1"));
        }
    }

    public sealed class FailOnce : IHangfireJob
    {
        public Task RunAsync(PerformContext context, CancellationToken cancellationToken)
        {
            if (context.GetJobParameter<int>("RetryCount") == 0)
            {
                throw new InvalidOperationException("secret-exception");
            }
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Retried_job_keeps_parent_but_has_new_span_and_no_exception_text()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        var builder = ConfigurationTests.Builder();
        var capture = new TraceCapture();
        builder.Services.AddZStackOpenTelemetry(builder.Configuration)
            .WithTracing(t => t.AddSource("Retry.Tests").AddProcessor(capture));
        builder.Services.AddZStackHangfire(_ => new InMemoryStorage()).AddZStackJob<FailOnce>().AddZStackHangfireServer();
        builder.Services.Configure<HangfireOptions>(options =>
        {
            options.Server.WorkerCount = 1;
            options.Server.SchedulePollingInterval = TimeSpan.FromMilliseconds(100);
            options.RetryAttempts = 1;
            options.RetryDelaysInSeconds = [1];
        });
        using var host = builder.Build();
        await host.StartAsync(ct);
        using var source = new ActivitySource("Retry.Tests");
        using var parent = source.StartActivity("submit");
        Assert.NotNull(parent);
        host.Services.GetRequiredService<IBackgroundJobClient>().EnqueueJob<FailOnce>();
        parent.Stop();
        while (capture.Completed.Count(a => a.OperationName == "Hangfire.Execute") < 2)
        {
            await Task.Delay(20, ct);
        }
        await host.StopAsync(ct);
        var attempts = capture.Completed.Where(a => a.OperationName == "Hangfire.Execute").ToArray();
        Assert.Equal([ActivityStatusCode.Error, ActivityStatusCode.Ok], attempts.Select(a => a.Status));
        Assert.NotEqual(attempts[0].SpanId, attempts[1].SpanId);
        Assert.All(attempts, a =>
        {
            Assert.Equal(parent.SpanId, a.ParentSpanId);
            Assert.Null(a.StatusDescription);
            Assert.Empty(a.Events);
        });
    }

    [Fact]
    public async Task Invalid_message_trace_context_and_failed_publish_do_not_leak_payloads()
    {
        var builder = ConfigurationTests.Builder();
        var capture = new TraceCapture();
        builder.Services.AddZStackOpenTelemetry(builder.Configuration).WithTracing(t => t.AddProcessor(capture));
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        var props = new MessageProperties
        {
            Headers = new Dictionary<string, object> { ["traceparent"] = new byte[1024] }
        };
        using (var consume = MessageTracing.Consume(props, 2))
        {
            Assert.NotNull(consume);
            Assert.Equal(3, consume.GetTagItem("zstack.messaging.attempt"));
            Assert.False(consume.HasRemoteParent);
        }
        var send = MessageTracing.Producer(context =>
        {
            Assert.Same(props.Headers, context.Properties.Headers);
            throw new InvalidOperationException("secret-message");
        });
        var ctx = new ProduceContext("exchange", "topic", false, false, props, default,
            host.Services, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await send(ctx));
        var activity = Assert.Single(capture.Completed, a => a.Kind == ActivityKind.Producer);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Null(activity.StatusDescription);
        Assert.Empty(activity.Events);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    public static TheoryData<string> Modes()
    {
        var modes = new TheoryData<string> { "pipeline" };
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PortVariable)))
        {
            modes.Add("rabbit-live");
        }
        return modes;
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Http_to_consumer_to_worker_to_sql_keeps_the_trace(string mode)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        var capture = new TraceCapture();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = "";
        builder.Services.AddZStackOpenTelemetry(builder.Configuration)
            .AddZStackAspNetCoreInstrumentation().WithTracing(t => t.AddProcessor(capture));
        var db = builder.Configuration.GetSection("DbConnection");
        db["ConnectionConfigs:0:DbType"] = "Sqlite";
        db["ConnectionConfigs:0:ConnectionString"] = "Data Source=:memory:";
        builder.Services.AddZStackSqlSugar(db);
        var jobs = builder.Configuration.GetSection("Hangfire");
        jobs["Server:WorkerCount"] = "1";
        builder.Services.AddZStackHangfire(_ => new InMemoryStorage(), jobs)
            .AddZStackJob<ReadJob>().AddZStackHangfireServer();

        var bus = builder.Configuration.GetSection("EventBus");
        var live = mode == "rabbit-live";
        var port = live ? Environment.GetEnvironmentVariable(PortVariable) : "1";
        Assert.True(ushort.TryParse(port, out var number) && number != 0);
        bus["Hosts:0:Host"] = "127.0.0.1";
        bus["Hosts:0:Port"] = port;
        bus["VirtualHost"] = "zstack_test_bus";
        bus["UserName"] = live ? Environment.GetEnvironmentVariable("ZSTACK_TEST_RABBITMQ_USER") : "test";
        bus["Password"] = live ? Environment.GetEnvironmentVariable("ZSTACK_TEST_RABBITMQ_PASSWORD") : "test";
        bus["Prefix"] = "zstack_test_" + Guid.NewGuid().ToString("N");
        builder.Services.AddZStackEasyNetQ(bus);
        if (live)
        {
            builder.Services.AddZStackConsumer<Order, Handler>("observed");
        }

        await using var app = builder.Build();
        app.MapPost("/checkout", async (CancellationToken token) =>
        {
            var order = new Order("secret-body");
            if (live)
            {
                await app.Services.GetRequiredService<IBus>().PubSub.PublishAsync(order, _ => { }, token);
            }
            else
            {
                await SimulateTransport(app.Services, order, token);
            }
        });
        await app.StartAsync(ct);
        using var client = new HttpClient();
        using var response = await client.PostAsync(app.Urls.Single() + "/checkout", null, ct);
        response.EnsureSuccessStatusCode();
        while (!capture.Completed.Any(a => a.OperationName == "Hangfire.Execute"))
        {
            await Task.Delay(20, ct);
        }
        await app.StopAsync(ct);
        var spans = capture.Completed.ToArray();
        var server = Assert.Single(spans, a => a.Kind == ActivityKind.Server);
        var send = Assert.Single(spans, a => a.OperationName == "EventBus.Publish");
        var receive = Assert.Single(spans, a => a.OperationName == "EventBus.Consume");
        var job = Assert.Single(spans, a => a.OperationName == "Hangfire.Execute");
        var sql = Assert.Single(spans, a => a.OperationName == "SqlSugar.Command");
        Assert.Equal(server.SpanId, send.ParentSpanId);
        Assert.Equal(send.SpanId, receive.ParentSpanId);
        Assert.Equal(receive.SpanId, job.ParentSpanId);
        Assert.Equal(job.SpanId, sql.ParentSpanId);
        Assert.Equal(server.TraceId, sql.TraceId);
        Assert.All(new[] { send, receive, job, sql }, a =>
        {
            Assert.Equal(ActivityStatusCode.Ok, a.Status);
            Assert.All(a.TagObjects, tag => Assert.DoesNotContain("secret-", tag.Value?.ToString() ?? ""));
        });
    }

    // 离线时只替换 AMQP 传输。保留发布管道、序列化、消费作用域和后台 Worker。
    private static async Task SimulateTransport(IServiceProvider sp, Order order, CancellationToken ct)
    {
        var serializer = sp.GetRequiredService<IMessageSerializationStrategy>();
        using var data = serializer.SerializeMessage(new Message<Order>(order));
        var headers = new Dictionary<string, object> { ["original"] = "untouched" };
        var properties = data.Properties with { Headers = headers };
        string? value = null;
        var publish = sp.GetRequiredService<ProducePipelineBuilder>().Use(_ => context =>
        {
            value = Assert.IsType<string>(context.Properties.Headers!["traceparent"]);
            return ValueTask.CompletedTask;
        }).Build();
        await publish(new ProduceContext("exchange", "topic", false, false, properties, data.Body, sp, ct));
        Assert.Single(headers);

        var processor = new DeliveryProcessor(sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ISerializer>(), sp.GetRequiredService<ITypeNameSerializer>(),
            sp.GetRequiredService<IErrorMessageSerializer>(), sp.GetRequiredService<IOptions<EventBusOptions>>().Value,
            (_, _, _) => throw new InvalidOperationException(), NullLogger.Instance);
        var route = new Route(typeof(Order), "orders", "exchange", null, "#",
            (provider, message, token) => new Handler(provider.GetRequiredService<IBackgroundJobClient>())
                .ConsumeAsync((Order)message, token));
        var deliver = processor.Create(route, ct, Task.CompletedTask);
        var info = new MessageReceivedInfo("consumer", 1, false, "exchange", "topic", route.Queue);
        var wire = properties with { Headers = new Dictionary<string, object> { ["traceparent"] = Encoding.ASCII.GetBytes(value!) } };
        Assert.Equal(AckStrategies.AckAsync, await deliver(data.Body, wire, info, ct));
    }
}
