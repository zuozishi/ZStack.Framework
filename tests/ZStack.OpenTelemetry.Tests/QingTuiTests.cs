using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Trace;
using ZStack.Caching;
using ZStack.QingTui;

namespace ZStack.OpenTelemetry.Tests;

public sealed class QingTuiTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Issued = """{"access_token":"secret-access","expires_in":7200,"refresh_token":"secret-refresh"}""";

    private static IHost CreateHost(TraceCapture capture, string ratio = "1")
    {
        var builder = ConfigurationTests.Builder();
        builder.Configuration["OpenTelemetry:SamplingRatio"] = ratio;
        builder.Services.AddZStackOpenTelemetry(builder.Configuration).WithTracing(t => t.AddProcessor(capture));
        return builder.Build();
    }

    internal static QingTuiClient Client(HttpClient http) => new(new()
    {
        AppId = "secret-app",
        Secret = "secret-credential",
        DisplayName = "secret-name",
        Host = "https://secret-platform.invalid/secret-prefix",
        TrustedWebOrigins = ["https://secret-origin.invalid"]
    }, http);

    internal static void CheckPrivacy(IEnumerable<Activity> activities)
    {
        Assert.All(activities, activity =>
        {
            Assert.DoesNotContain("secret-", activity.OperationName);
            Assert.DoesNotContain("secret-", activity.DisplayName);
            Assert.Null(activity.StatusDescription);
            Assert.Empty(activity.Events);
            Assert.All(activity.TagObjects, pair =>
            {
                Assert.DoesNotContain("secret-", pair.Key);
                var value = pair.Value?.ToString() ?? "";
                Assert.DoesNotContain("secret-", value);
                Assert.DoesNotContain("://", value);
                Assert.DoesNotContain("?", value);
            });
        });
    }

    private static Activity Request(TraceCapture capture, string operation) =>
        Assert.Single(capture.Completed, span => span.OperationName == "QingTui.Request" &&
            Equals(span.GetTagItem("zstack.qingtui.operation"), operation));

    [Fact]
    public async Task Memory_cache_spans_belong_to_credential_loads_and_exclude_sensitive_values()
    {
        var capture = new TraceCapture();
        var builder = ConfigurationTests.Builder();
        using var http = new HttpClient(new Replies(Issued));
        builder.Services.AddZStackOpenTelemetry(builder.Configuration).WithTracing(t => t.AddProcessor(capture));
        builder.Services.AddZStackQingTui(o => o.Clients.Add(new() { AppId = "secret-app", Secret = "secret-key" }), _ => http)
            .AddZStackMemoryCache(configure: o => o.Prefix = "secret-prefix");
        using var host = builder.Build();
        await host.StartAsync(Token);
        var client = host.Services.GetRequiredService<IQingTuiClientService>().Get("secret-app");
        await client.GetAccessTokenAsync(Token);
        await client.GetAccessTokenAsync(Token);
        var loads = capture.Completed.Where(a => a.OperationName == "QingTui.Credential").ToArray();
        Assert.Equal(["miss", "hit"], loads.Select(a => a.GetTagItem("zstack.qingtui.cache")));
        var cache = capture.Completed.Where(a => a.Source.Name == "ZStack.Caching").ToArray();
        Assert.Equal(["miss", "ok", "hit"], cache.Select(a => a.GetTagItem("cache.result")));
        Assert.Equal([loads[0].SpanId, loads[0].SpanId, loads[1].SpanId], cache.Select(a => a.ParentSpanId));
        Assert.All(cache, a =>
        {
            Assert.Equal("memory", a.GetTagItem("cache.backend"));
            Assert.Equal(3, a.TagObjects.Count());
        });
        CheckPrivacy(capture.Completed);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task Expiration_refresh_and_retry_belong_to_one_successful_read()
    {
        var capture = new TraceCapture();
        using var host = CreateHost(capture);
        await host.StartAsync(Token);
        using var http = new HttpClient(new Replies(Issued, """{"errcode":42001,"errmsg":"secret-rejection"}""",
            """{"access_token":"secret-second","expires_in":7200}""", """{"open_id":"secret-open"}"""));
        var parent = Activity.Current;
        Assert.Equal("secret-open", await Client(http).GetOpenIdAsync("secret-user", Token));
        Assert.Same(parent, Activity.Current);

        var read = Request(capture, "member.openid");
        Assert.Equal(ActivityKind.Client, read.Kind);
        Assert.Equal(1, read.GetTagItem("zstack.qingtui.retry_count"));
        Assert.Equal(42001, read.GetTagItem("zstack.qingtui.retry_code"));
        Assert.Equal(200, read.GetTagItem("http.response.status_code"));
        Assert.Null(read.GetTagItem("error.type"));
        var credentials = capture.Completed.Where(a => a.OperationName == "QingTui.Credential").ToArray();
        Assert.Equal(["miss", "refresh"], credentials.Select(a => a.GetTagItem("zstack.qingtui.cache")));
        Assert.All(credentials, span => Assert.Equal(read.SpanId, span.ParentSpanId));
        Assert.Equal(credentials[0].SpanId, Request(capture, "token.issue").ParentSpanId);
        Assert.Equal(credentials[1].SpanId, Request(capture, "token.refresh").ParentSpanId);
        Assert.All(capture.Completed, span =>
        {
            Assert.Equal("ZStack.QingTui", span.Source.Name);
            Assert.Equal(read.TraceId, span.TraceId);
            Assert.Equal(ActivityStatusCode.Ok, span.Status);
        });
        CheckPrivacy(capture.Completed);
        await host.StopAsync(Token);
    }

    [Theory]
    [InlineData("""{"errcode":42403,"errmsg":"secret-error"}""", "Platform", 42403)]
    [InlineData("""{"errcode":0,"other":"secret-response"}""", "InvalidResponse", null)]
    [InlineData(null, "Transport", null)]
    public async Task Failed_sends_are_classified_after_decoding_and_never_replayed(string? body,
        string failure, int? code)
    {
        var capture = new TraceCapture();
        using var host = CreateHost(capture);
        await host.StartAsync(Token);
        var replies = new Replies(Issued, body);
        using var http = new HttpClient(replies);
        var error = await Assert.ThrowsAsync<QingTuiException>(() => Client(http).SendTextMessageAsync(
            QingTuiRecipient.Single("secret-user"), "secret-payload", Token));
        Assert.Equal(2, replies.Calls);
        Assert.Equal(failure, error.Failure.ToString());
        var request = Request(capture, "message.send");
        Assert.Equal(ActivityStatusCode.Error, request.Status);
        Assert.Equal("text", request.GetTagItem("zstack.qingtui.message.type"));
        Assert.Equal("single", request.GetTagItem("zstack.qingtui.recipient"));
        Assert.Equal(failure, request.GetTagItem("error.type"));
        Assert.Equal(code, request.GetTagItem("zstack.qingtui.error_code"));
        Assert.Equal(body is null ? 503 : 200, request.GetTagItem("http.response.status_code"));
        Assert.Null(request.GetTagItem("zstack.qingtui.retry_count"));
        CheckPrivacy(capture.Completed);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task Signatures_use_cached_ticket_and_qr_exchange_has_its_own_operation()
    {
        var capture = new TraceCapture();
        using var host = CreateHost(capture);
        await host.StartAsync(Token);
        using var http = new HttpClient(new Replies(Issued, """{"ticket":"secret-ticket","expires_in":3600}""",
            """{"open_id":"secret-open","access_token":"secret-access","refresh_token":"secret-refresh"}""",
            """{"openid":"secret-open"}"""));
        var client = Client(http);
        const string page = "https://secret-origin.invalid/page?code=secret-code#section";
        await client.GetJsSignatureAsync(page, Token);
        await client.GetJsSignatureAsync(page, Token);
        var qr = new QingTuiQrClient(http, "secret-qr-id", "secret-qr-key", []);
        await qr.ExchangeAsync("secret-qr-code", Token);
        await client.GetLoginUserInfoAsync("secret-login-code", Token);
        Assert.Equal(ActivityStatusCode.Ok, Request(capture, "qr.exchange").Status);
        Assert.Equal(ActivityStatusCode.Ok, Request(capture, "web.login").Status);
        var tickets = capture.Completed.Where(a => Equals(a.GetTagItem("zstack.qingtui.credential"), "ticket")).ToArray();
        Assert.Equal(["miss", "hit"], tickets.Select(a => a.GetTagItem("zstack.qingtui.cache")));
        Assert.Equal(tickets[0].SpanId, Request(capture, "ticket.get").ParentSpanId);
        Assert.Equal(capture.Completed.Where(a => a.OperationName == "QingTui.Sign").Select(a => a.SpanId),
            tickets.Select(a => a.ParentSpanId));
        CheckPrivacy(capture.Completed);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task Batch_receipts_expose_only_aggregate_failures()
    {
        var capture = new TraceCapture();
        using var host = CreateHost(capture);
        await host.StartAsync(Token);
        using var http = new HttpClient(new Replies(Issued,
            """{"code":0,"data":{"send_result":[{"open_id":"secret-a"},{"open_id":"secret-b","msg_id":"secret-id"}]}}"""));
        var receipts = await Client(http).SendProcessMessageAsync(
            QingTuiRecipient.Many(["secret-a", "secret-b", "secret-c"]),
            new("secret-title", "secret-body", "https://secret-page.invalid"), QingTuiProcessProtocol.Bearer, Token);
        Assert.Equal(3, receipts.Count);
        var send = Request(capture, "process.send");
        Assert.Equal(1, send.GetTagItem("zstack.qingtui.process.failed"));
        Assert.Equal(1, send.GetTagItem("zstack.qingtui.process.unknown"));
        Assert.Equal("DeliveryFailed", send.GetTagItem("error.type"));
        Assert.Equal(ActivityStatusCode.Error, send.Status);
        CheckPrivacy(capture.Completed);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task Credential_failure_never_reports_a_cache_hit_or_business_http_status()
    {
        var capture = new TraceCapture();
        using var host = CreateHost(capture);
        await host.StartAsync(Token);
        var replies = new Replies();
        using var http = new HttpClient(replies);
        var client = new QingTuiClient(new() { AppId = "secret-app", Secret = "secret-key" }, http, new BrokenStore());
        await Assert.ThrowsAsync<QingTuiException>(() => client.GetMemberAsync("secret-member", Token));
        Assert.Equal(0, replies.Calls);
        var operation = Request(capture, "member.get");
        Assert.Null(operation.GetTagItem("http.response.status_code"));
        var lookup = Assert.Single(capture.Completed, a => a.OperationName == "QingTui.Credential");
        Assert.Null(lookup.GetTagItem("zstack.qingtui.cache"));
        Assert.Equal(operation.SpanId, lookup.ParentSpanId);
        Assert.All(capture.Completed, a =>
        {
            Assert.Equal(ActivityStatusCode.Error, a.Status);
            Assert.Equal("Credentials", a.GetTagItem("error.type"));
        });
        CheckPrivacy(capture.Completed);
        await host.StopAsync(Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_stream_contains_both_requests_without_recording_deltas(bool fail)
    {
        var capture = new TraceCapture();
        using var host = CreateHost(capture);
        await host.StartAsync(Token);
        using var http = new HttpClient(new Replies(Issued,
            """{"errcode":0,"data":{"msgId":"secret-message","appMsgId":"secret-app-message"}}""", ""));
        var result = Client(http).SendTextStreamAsync(QingTuiRecipient.Single("secret-open"),
            "secret-trigger", 42, Deltas(), Token);
        if (fail)
            await Assert.ThrowsAsync<QingTuiException>(() => result);
        else
            Assert.Equal("secret-message", (await result).MessageId);

        var stream = Assert.Single(capture.Completed, span => span.OperationName == "QingTui.Stream");
        var placeholder = Request(capture, "stream.placeholder");
        var send = Request(capture, "stream.send");
        Assert.Equal(ActivityStatusCode.Ok, placeholder.Status);
        Assert.Equal(stream.SpanId, placeholder.ParentSpanId);
        Assert.Equal(stream.SpanId, send.ParentSpanId);
        Assert.Equal(fail ? ActivityStatusCode.Error : ActivityStatusCode.Ok, stream.Status);
        Assert.Equal(stream.Status, send.Status);
        Assert.All(capture.Completed, span => Assert.Equal(stream.TraceId, span.TraceId));
        CheckPrivacy(capture.Completed);
        await host.StopAsync(Token);

        async IAsyncEnumerable<string> Deltas()
        {
            yield return "secret-first";
            await Task.Yield();
            if (fail)
                throw new InvalidOperationException("secret-producer");
            yield return "secret-second";
        }
    }

    [Fact]
    public async Task Canceling_one_waiter_does_not_end_the_shared_refresh()
    {
        var capture = new TraceCapture();
        using var host = CreateHost(capture);
        await host.StartAsync(Token);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new BlockingIssue(gate.Task));
        var client = Client(http);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var first = client.GetOpenIdAsync("secret-first", stop.Token);
        var second = client.GetOpenIdAsync("secret-second", Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var canceled = Assert.Single(capture.Completed);
        Assert.Equal(true, canceled.GetTagItem("zstack.qingtui.canceled"));
        Assert.Equal(ActivityStatusCode.Unset, canceled.Status);
        gate.SetResult();
        Assert.Equal("secret-open", await second);
        Assert.Equal(ActivityStatusCode.Ok, Request(capture, "token.issue").Status);
        Assert.Single(capture.Completed, span => span.OperationName == "QingTui.Credential");
        CheckPrivacy(capture.Completed);
        await host.StopAsync(Token);
    }

    [Theory]
    [InlineData("1", ActivityTraceFlags.None, 0)]
    [InlineData("0", ActivityTraceFlags.Recorded, 3)]
    public async Task Nested_qingtui_spans_respect_the_parent_sampling_decision(string ratio, ActivityTraceFlags flags,
        int expected)
    {
        var capture = new TraceCapture();
        using var host = CreateHost(capture, ratio);
        await host.StartAsync(Token);
        using var http = new HttpClient(new Replies(Issued, """{"open_id":"secret-open"}"""));
        using var parent = new Activity("caller").SetParentId(ActivityTraceId.CreateRandom(),
            ActivitySpanId.CreateRandom(), flags).Start();
        Assert.Equal("secret-open", await Client(http).GetOpenIdAsync("secret-user", Token));
        Assert.Same(parent, Activity.Current);
        Assert.Equal(expected, capture.Completed.Count);
        Assert.All(capture.Completed, span => Assert.Equal(parent.TraceId, span.TraceId));
        await host.StopAsync(Token);
    }

    private sealed class BrokenStore : IQingTuiCredentialStore
    {
        public Task<QingTuiCredential> GetOrUpdateAsync(string key, Func<QingTuiCredential, bool> reusable,
            Func<QingTuiCredential?, CancellationToken, Task<QingTuiCredential>> renew, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("secret-store");
    }

    internal sealed class Replies(params string?[] bodies) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is { } content)
                await content.CopyToAsync(Stream.Null, cancellationToken);
            var body = bodies[Calls++];
            return body is null
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("secret-error") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    private sealed class BlockingIssue(Task gate) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var issue = request.RequestUri!.AbsolutePath.EndsWith("/v1/token", StringComparison.Ordinal);
            if (issue)
                await gate.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(issue ? Issued : """{"open_id":"secret-open"}""")
            };
        }
    }
}
