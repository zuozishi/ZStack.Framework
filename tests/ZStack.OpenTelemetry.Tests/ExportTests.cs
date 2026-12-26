using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using ZStack.OpenTelemetry.AspNetCore;
using ZStack.QingTui;
using ZStack.SqlSugar;

namespace ZStack.OpenTelemetry.Tests;

public sealed class ExportTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Collector_receives_only_metrics_and_traces_on_the_selected_protocol(bool grpc)
    {
        var received = new ConcurrentQueue<(string Path, string Body)>();
        var server = WebApplication.CreateSlimBuilder();
        server.Logging.ClearProviders();
        server.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0,
            endpoint => endpoint.Protocols = grpc ? HttpProtocols.Http2 : HttpProtocols.Http1));
        await using var collector = server.Build();
        collector.Run(async context =>
        {
            if (context.Request.Method == "GET")
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            using var bytes = new MemoryStream();
            await context.Request.Body.CopyToAsync(bytes, context.RequestAborted);
            var body = Encoding.UTF8.GetString(bytes.ToArray());
            received.Enqueue((context.Request.Path.Value!, body));
            if (grpc)
            {
                context.Response.ContentType = "application/grpc";
                context.Response.DeclareTrailer("grpc-status");
                await context.Response.Body.WriteAsync(new byte[5], context.RequestAborted);
                context.Response.AppendTrailer("grpc-status", "0");
            }
            else
            {
                context.Response.ContentType = "application/x-protobuf";
            }
        });
        await collector.StartAsync(Token);

        var builder = ConfigurationTests.Builder();
        builder.Configuration["OpenTelemetry:ServiceName"] = "lower-priority";
        builder.Configuration["OTEL_SERVICE_NAME"] = "checkout-export-test";
        builder.Configuration["OpenTelemetry:Metrics:0"] = "Checkout.Metric";
        builder.Configuration["OpenTelemetry:Traces:0"] = "Checkout.Trace";
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = collector.Urls.Single() + (grpc ? "" : "/collector/");
        if (!grpc)
        {
            builder.Configuration["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf";
        }
        builder.Services.AddZStackOpenTelemetry(builder.Configuration).AddZStackAspNetCoreInstrumentation();
        using var host = builder.Build();
        await host.StartAsync(Token);
        using var meter = new Meter("Checkout.Metric");
        using var source = new ActivitySource("Checkout.Trace");
        using (source.StartActivity("checkout.complete"))
        {
            meter.CreateCounter<long>("checkout.orders").Add(42);
            using var platform = new HttpClient(new QingTuiTests.Replies(
                """{"access_token":"secret-wire-access","refresh_token":"secret-wire-refresh","expires_in":7200}""",
                """{"errcode":46001,"errmsg":"secret-wire-platform"}"""));
            var error = await Assert.ThrowsAsync<QingTuiException>(() => QingTuiTests.Client(platform)
                .SendTextMessageAsync(QingTuiRecipient.Single("secret-wire-recipient"), "secret-wire-body", Token));
            Assert.Equal(46001, error.ErrorCode);
            if (!grpc)
            {
                using var http = new HttpClient();
                http.DefaultRequestHeaders.UserAgent.ParseAdd("secret-wire-agent");
                using var response = await http.GetAsync(collector.Urls.Single() + "/secret-wire-path?token=secret-wire-query", Token);
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            }
        }
        host.Services.GetRequiredService<ILogger<ExportTests>>().LogInformation("LOG_NOT_FOR_EXPORT");
        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush(10000));
        Assert.True(host.Services.GetRequiredService<MeterProvider>().ForceFlush(10000));

        var traces = grpc ? "/opentelemetry.proto.collector.trace.v1.TraceService/Export" : "/collector/v1/traces";
        var metrics = grpc ? "/opentelemetry.proto.collector.metrics.v1.MetricsService/Export" : "/collector/v1/metrics";
        var calls = received.ToArray();
        Assert.Contains(calls, c => c.Path == traces && c.Body.Contains("checkout.complete"));
        Assert.Contains(calls, c => c.Path == traces && c.Body.Contains("ZStack.QingTui") && c.Body.Contains("message.send"));
        Assert.Contains(calls, c => c.Path == traces && c.Body.Contains("QingTui.Credential"));
        Assert.Contains(calls, c => c.Path == traces && c.Body.Contains("zstack.qingtui.error_code"));
        Assert.Contains(calls, c => c.Path == metrics && c.Body.Contains("checkout.orders"));
        Assert.Contains(calls, c => c.Path == metrics && c.Body.Contains("dotnet.gc."));
        if (!grpc)
        {
            Assert.Contains(calls, c => c.Path == metrics && c.Body.Contains("http.client.request.duration"));
            Assert.Contains(calls, c => c.Path == metrics && c.Body.Contains("http.server.request.duration"));
            Assert.Contains(calls, c => c.Path == traces && c.Body.Contains("System.Net.Http"));
            Assert.Contains(calls, c => c.Path == traces && c.Body.Contains("Microsoft.AspNetCore"));
        }
        Assert.All(calls, call =>
        {
            Assert.True(call.Path == traces || call.Path == metrics);
            Assert.Contains("checkout-export-test", call.Body);
            Assert.DoesNotContain("lower-priority", call.Body);
            Assert.DoesNotContain("LOG_NOT_FOR_EXPORT", call.Body);
            Assert.DoesNotContain("secret-", call.Body);
        });
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task Http_client_server_and_real_SqlSugar_read_have_one_trace_and_exclude_request_values()
    {
        var capture = new TraceCapture();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = "";
        builder.Configuration["OpenTelemetry:Traces:0"] = "Web.Tests";
        builder.Services.AddZStackOpenTelemetry(builder.Configuration)
            .AddZStackAspNetCoreInstrumentation().WithTracing(t => t.AddProcessor(capture));
        var section = builder.Configuration.GetSection("DbConnection");
        section["ConnectionConfigs:0:DbType"] = "Sqlite";
        section["ConnectionConfigs:0:ConnectionString"] = "Data Source=:memory:";
        builder.Services.AddZStackSqlSugar(section);
        await using var web = builder.Build();
        web.MapGet("/orders/{id}", (ISqlSugarService services) =>
            Results.Ok(services.Get().Ado.GetInt("select 42 /* secret-statement */")));
        await web.StartAsync(Token);

        using var http = new HttpClient();
        using var source = new ActivitySource("Web.Tests");
        using var root = source.StartActivity("checkout");
        http.DefaultRequestHeaders.UserAgent.ParseAdd("secret-agent");
        http.DefaultRequestHeaders.Add("Authorization", "Bearer secret-auth");
        using var response = await http.GetAsync(web.Urls.Single() + "/orders/secret-path?key=secret-query", Token);
        Assert.Equal("42", await response.Content.ReadAsStringAsync(Token));
        await web.StopAsync(Token);
        Assert.NotNull(root);
        root.Stop();
        var spans = capture.Completed.Where(a => a.TraceId == root.TraceId).ToList();
        var client = Assert.Single(spans, a => a.Source.Name == "System.Net.Http");
        var server = Assert.Single(spans, a => a.Source.Name == "Microsoft.AspNetCore");
        var command = Assert.Single(spans, a => a.OperationName == "SqlSugar.Command");
        Assert.Equal(root.SpanId, client.ParentSpanId);
        Assert.Equal(client.SpanId, server.ParentSpanId);
        Assert.Equal(server.SpanId, command.ParentSpanId);
        Assert.Equal("/orders/{id}", server.GetTagItem("http.route"));
        Assert.Equal(ActivityStatusCode.Ok, command.Status);
        Assert.All(spans, span =>
        {
            Assert.DoesNotContain("secret-", span.DisplayName);
            Assert.DoesNotContain("secret-", span.StatusDescription ?? "");
            Assert.All(span.TagObjects, tag => Assert.DoesNotContain("secret-", tag.Value?.ToString() ?? ""));
            Assert.Empty(span.Events);
        });
    }
}
