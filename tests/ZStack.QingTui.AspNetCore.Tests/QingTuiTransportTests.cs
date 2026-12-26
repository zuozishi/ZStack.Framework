using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ZStack.QingTui.AspNetCore.Tests;

public sealed class QingTuiTransportTests
{
    [Fact]
    public async Task Stream_flushes_each_delta_over_one_chunked_https_request_before_completing()
    {
        var token = TestContext.Current.CancellationToken;
        using var key = RSA.Create(2048);
        var certRequest = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        certRequest.CertificateExtensions.Add(san.Build());
        using var generated = certRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        // Windows Schannel 需要通过密钥提供程序访问测试私钥。
        using var cert = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(cert)));
        await using var app = builder.Build();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lines = new List<JsonElement>();
        var streams = 0;
        var placeholders = 0;
        string? transport = null;
        app.MapGet("/api/v1/token", () => new { access_token = "loopback", expires_in = 7200 });
        app.MapPost("/api/v1/message/text/stream/send/placeholder", (HttpRequest request) =>
        {
            Interlocked.Increment(ref placeholders);
            return request.Headers.Authorization == "Bearer loopback"
                ? Results.Json(new { errcode = 0, data = new { msgId = "m", appMsgId = "a" } })
                : Results.Unauthorized();
        });
        app.MapPost("/api/v1/message/text/stream/send/single", async (HttpRequest request) =>
        {
            Interlocked.Increment(ref streams);
            transport = $"{request.Protocol} {request.Headers.TransferEncoding} {request.ContentType}";
            if (request.Headers.Authorization != "Bearer loopback" || request.QueryString.HasValue)
                return Results.Unauthorized();

            using var reader = new StreamReader(request.Body);
            while (await reader.ReadLineAsync(request.HttpContext.RequestAborted) is { } line)
            {
                lines.Add(JsonSerializer.Deserialize<JsonElement>(line));
                received.TrySetResult();
            }
            return Results.NoContent();
        });

        await app.StartAsync(token);
        using var http = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (request, peer, _, _) =>
                request.RequestUri?.IsLoopback == true && cert.Equals(peer)
        });
        var client = new QingTuiClient(new() { AppId = "test", Secret = "test", Host = app.Urls.Single() + "/api" }, http);
        var receipt = await client.SendTextStreamAsync(QingTuiRecipient.Single("open"), "trigger", 1, Deltas(), token);
        Assert.Equal(new QingTuiStreamReceipt("m", "a"), receipt);
        Assert.Equal(1, placeholders);
        Assert.Equal(1, streams);
        Assert.Equal("HTTP/1.1 chunked application/x-ndjson", transport);
        Assert.Equal([1, 1, 2], lines.Select(x => x.GetProperty("status").GetInt32()));
        Assert.Equal(["第\n一", "段", "第\n一段"], lines.Select(x => x.GetProperty("message").GetString()));

        async IAsyncEnumerable<string> Deltas()
        {
            yield return "第\n一";
            // 只有服务端已读到第一段才生成第二段，验证 HTTP 传输没有缓存整条消息。
            await received.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            yield return "段";
        }
    }
}
