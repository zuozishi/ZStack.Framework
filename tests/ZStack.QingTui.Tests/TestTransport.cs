using System.Collections.Concurrent;
using System.Net;

namespace ZStack.QingTui.Tests;

internal sealed class TestTransport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    : HttpMessageHandler
{
    public const string Issue = """{"expires_in":7200,"refresh_token":"long/lived+1","access_token":"opaque+1&b"}""";
    public const string Renew = """{"expires_in":7200,"access_token":"new-token"}""";
    public ConcurrentQueue<Uri> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request.RequestUri!);
        return send(request, cancellationToken);
    }

    public static TestTransport Sequence(params string[] responses)
    {
        var replies = new ConcurrentQueue<string>(responses);
        return new TestTransport((_, _) => Task.FromResult(Ok(replies.TryDequeue(out var value) ? value : "{}")));
    }

    public static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    public static QingTuiClientOptions Options(string id = "app") => new()
    {
        AppId = id,
        Secret = "private+=&",
        DisplayName = "显示名",
        TrustedWebOrigins = ["https://business.test"]
    };
}

internal sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 26, 11, 15, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _now.Ticks;
    public void Advance(TimeSpan time) => _now += time;
}
