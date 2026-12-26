using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using OpenTelemetry;
using OpenTelemetry.Trace;
using ZStack.OpenTelemetry.AspNetCore;
using ZStack.QingTui;
using ZStack.QingTui.AspNetCore;
using static ZStack.QingTui.AspNetCore.Tests.WebhookFixture;

namespace ZStack.OpenTelemetry.Tests;

public sealed class QingTuiCallbackTests
{
    private static WebApplication Create(TraceCapture capture) => Build(services =>
        services.AddZStackOpenTelemetry(new ConfigurationBuilder().Build())
            .AddZStackAspNetCoreInstrumentation().WithTracing(t => t.AddProcessor(capture)));

    [Fact]
    public async Task Signed_callback_reaches_the_http_client_once_and_excludes_identifiers()
    {
        var capture = new TraceCapture();
        await using var app = Create(capture);
        var sends = 0;
        app.MapGet("/v1/token", () => new { access_token = "secret-access", expires_in = 7200 });
        app.MapPost("/v1/message/text/send/single", () =>
        {
            Interlocked.Increment(ref sends);
            return new { errcode = 0, data = "secret-receipt" };
        });
        using var outbound = new HttpClient(new Loopback(app));
        var api = QingTuiTests.Client(outbound);
        app.MapZStackQingTuiMessages(MessagePath, MessageOptions(), (message, _, token) =>
            api.SendTextMessageAsync(QingTuiRecipient.Single(message.OpenId), "secret-reply", token));

        using var client = await StartAsync(app);
        const string payload = """
            {"domain_id":"test-domain","appid":"orders","msg_type":"secret-unknown","openid":"secret-user",
             "content":"secret-content","id":"secret-id"}
            """;
        var cipher = Encrypt(payload);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, Url(cipher), cipher));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, Url(cipher), cipher));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(client, Url(cipher, token: "wrong"), cipher));
        using var challenge = await client.GetAsync(Url(Encrypt("secret-challenge"), true), Token);
        Assert.Equal(HttpStatusCode.OK, challenge.StatusCode);
        await app.StopAsync(Token);

        Assert.Equal(1, sends);
        var spans = capture.Completed.ToArray();
        var callbacks = spans.Where(a => a.Source.Name == "ZStack.QingTui.AspNetCore").ToArray();
        Assert.Equal(["processed", "duplicate", null, "challenge"],
            callbacks.Select(a => a.GetTagItem("zstack.qingtui.result")));
        Assert.All(callbacks, a =>
        {
            Assert.Equal("QingTui.Callback", a.OperationName);
            Assert.Equal("message", a.GetTagItem("zstack.qingtui.callback"));
            Assert.Contains(spans, server => server.Kind == ActivityKind.Server && server.SpanId == a.ParentSpanId);
        });
        Assert.Equal(ActivityStatusCode.Error, callbacks[2].Status);
        Assert.Equal("Forbidden", callbacks[2].GetTagItem("error.type"));
        var send = Assert.Single(spans, a => Equals(a.GetTagItem("zstack.qingtui.operation"), "message.send"));
        var credentials = Assert.Single(spans, a => a.OperationName == "QingTui.Credential");
        var issue = Assert.Single(spans, a => Equals(a.GetTagItem("zstack.qingtui.operation"), "token.issue"));
        Assert.Equal(callbacks[0].SpanId, send.ParentSpanId);
        Assert.Equal(send.SpanId, credentials.ParentSpanId);
        Assert.Equal(credentials.SpanId, issue.ParentSpanId);
        foreach (var request in new[] { issue, send })
        {
            Assert.Equal(callbacks[0].TraceId, request.TraceId);
            var http = Assert.Single(spans, a => a.Source.Name == "System.Net.Http" && a.ParentSpanId == request.SpanId);
            Assert.Equal(request.TraceId, http.TraceId);
        }
        QingTuiTests.CheckPrivacy(spans);
        Assert.All(spans.SelectMany(s => s.TagObjects), tag =>
        {
            Assert.DoesNotContain(cipher, tag.Value?.ToString() ?? "");
            Assert.DoesNotContain("signature=", tag.Value?.ToString() ?? "");
        });
    }

    [Fact]
    public async Task Assistant_challenge_handler_failure_and_retry_are_distinct()
    {
        var capture = new TraceCapture();
        await using var app = Create(capture);
        var attempts = 0;
        app.MapZStackQingTuiEvents(EventPath, EventOptions(), (_, _, _) =>
            Interlocked.Increment(ref attempts) == 1
                ? throw new InvalidOperationException("secret-handler")
                : Task.CompletedTask);
        using var client = await StartAsync(app);
        client.DefaultRequestHeaders.Add("Test-Access", "grant");
        using var body = new StringContent("""{"CHALLENGE":"secret-challenge"}""");
        using var result = await client.PostAsync(EventPath, body, Token);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var payload = Event.Replace("app_mention", "secret-type").Replace("测试", "secret-text");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await PostAsync(client, EventPath, payload));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, EventPath, payload));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, EventPath, payload));
        await app.StopAsync(Token);
        var callbacks = capture.Completed.Where(a => a.OperationName == "QingTui.Callback").ToArray();
        Assert.Equal(["challenge", "failed", "processed", "duplicate"],
            callbacks.Select(a => a.GetTagItem("zstack.qingtui.result")));
        Assert.Equal([ActivityStatusCode.Ok, ActivityStatusCode.Error, ActivityStatusCode.Ok, ActivityStatusCode.Ok],
            callbacks.Select(a => a.Status));
        Assert.All(callbacks, a => Assert.Equal("event", a.GetTagItem("zstack.qingtui.callback")));
        Assert.Equal(503, callbacks[1].GetTagItem("http.response.status_code"));
        QingTuiTests.CheckPrivacy(capture.Completed);
    }

    // 测试只替换目的地，保留原始凭据查询参数、HTTP 传输和宿主自动采集。
    private sealed class Loopback(WebApplication app)
        : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var source = request.RequestUri!;
            var path = source.AbsolutePath switch
            {
                "/secret-prefix/v1/token" => "/v1/token",
                "/secret-prefix/v1/message/text/send/single" => "/v1/message/text/send/single",
                _ => throw new InvalidOperationException()
            };
            request.RequestUri = new Uri(app.Urls.Single() + path + source.Query);
            return base.SendAsync(request, token);
        }
    }
}
