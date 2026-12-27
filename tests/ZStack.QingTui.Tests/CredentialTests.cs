using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static ZStack.QingTui.Tests.TestTransport;

namespace ZStack.QingTui.Tests;

public sealed class CredentialTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Clients:1")]
    [InlineData("Clients:0:unknown-placeholder")]
    public void BindingFailureDoesNotIncludeInputOrInnerException(string key)
    {
        const string value = "invalid-credential-placeholder";
        var section = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["QingTuiClient:Clients:0:AppId"] = "offline",
            ["QingTuiClient:Clients:0:Secret"] = "test-only",
            ["QingTuiClient:" + key] = value
        }).Build().GetRequiredSection("QingTuiClient");
        var services = new ServiceCollection();
        var error = Assert.Throws<InvalidOperationException>(() => services.AddZStackQingTui(section));
        Assert.DoesNotContain(value, error.ToString());
        Assert.DoesNotContain("unknown-placeholder", error.ToString());
        Assert.Null(error.InnerException);
        Assert.Empty(services);
    }

    [Fact]
    public void ExplicitConfigurationKeepsTheCallersException()
    {
        var failure = new InvalidOperationException("callback failed");
        var services = new ServiceCollection();
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
            services.AddZStackQingTui(_ => throw failure)));
    }

    [Fact]
    public async Task ClientPoolIsPerHostAndCredentialsArePerApplication()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["QingTuiClient:Host"] = "https://api.example.net/qt",
            ["QingTuiClient:Clients:0:AppId"] = "a",
            ["QingTuiClient:Clients:0:DisplayName"] = "一号",
            ["QingTuiClient:Clients:0:Secret"] = "mock",
            ["QingTuiClient:Clients:1:AppId"] = "b",
            ["QingTuiClient:Clients:1:Secret"] = "fake"
        }).Build();
        var stub = Sequence(Issue, """{"access_token":"B","expires_in":3600}""", Renew);
        using var http = new HttpClient(stub);
        var services = new ServiceCollection().AddZStackQingTui(config.GetRequiredSection("QingTuiClient"), _ => http);
        using var first = services.BuildServiceProvider();
        using var second = services.BuildServiceProvider();
        var pool = first.GetRequiredService<IQingTuiClientService>();
        var a = pool.Get("a");
        Assert.Equal("一号", a.DisplayName);
        Assert.Equal("a", a.AppId);
        Assert.Empty(stub.Requests);
        Assert.Equal("opaque+1&b", await a.GetAccessTokenAsync(Ct));
        Assert.Equal("B", await pool.Get("b").GetAccessTokenAsync(Ct));
        Assert.Equal("opaque+1&b", await a.GetAccessTokenAsync(Ct));
        Assert.Equal("new-token", await second.GetRequiredService<IQingTuiClientService>().Get("a").GetAccessTokenAsync(Ct));
        Assert.Equal(3, stub.Requests.Count);
        Assert.All(stub.Requests, uri => Assert.Equal("https://api.example.net/qt/v1/token", uri.GetLeftPart(UriPartial.Path)));
        Assert.Throws<KeyNotFoundException>(() => pool.Get("missing"));
        var extra = new QingTuiClient(Options("extra"), http);
        pool.Add(extra);
        Assert.Same(extra, pool.Get("extra"));
        Assert.Throws<InvalidOperationException>(() => pool.Add(extra));
        Assert.Throws<InvalidOperationException>(() => services.AddZStackQingTui(config.GetSection("QingTuiClient")));
    }

    [Fact]
    public void DefaultTransportResolvesWithoutNetworkAndSnapshotsOptions()
    {
        var settings = Options();
        using var services = new ServiceCollection().AddZStackQingTui(o => o.Clients.Add(settings)).BuildServiceProvider();
        settings.AppId = "modified";
        settings.TrustedWebOrigins[0] = "https://other.test";
        var client = services.GetRequiredService<IQingTuiClientService>().Get("app");
        Assert.Equal("open.qingtui.com", client.GetAuthorizationUri("https://business.test/").Host);
        Assert.Throws<ArgumentException>(() => client.GetAuthorizationUri("https://other.test/"));
    }

    [Theory]
    [InlineData("http://open.qingtui.com")]
    [InlineData("https://user:pw@open.qingtui.com")]
    [InlineData("https://open.qingtui.com/?secret=bad")]
    [InlineData("https://open.qingtui.com/#fragment")]
    [InlineData("/relative")]
    public void HostValidationHappensAtRegistration(string host)
    {
        var services = new ServiceCollection();
        var app = Options();
        app.Host = host;
        var error = Assert.Throws<ArgumentException>(() => services.AddZStackQingTui(o => o.Clients.Add(app)));
        Assert.DoesNotContain(host, error.ToString());
        Assert.Empty(services);
    }

    [Fact]
    public void IncompleteAndDuplicateRegistrationsAreRejectedBeforeAddingServices()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => services.AddZStackQingTui(_ => { }));
        Assert.Throws<ArgumentException>(() => services.AddZStackQingTui(o => o.Clients.AddRange([Options(), Options()])));
        Assert.Throws<ArgumentException>(() => services.AddZStackQingTui(o => o.Clients.Add(new() { AppId = "a" })));
        Assert.Empty(services);
    }

    [Fact]
    public async Task ConcurrentCallersShareTheRefreshButCancelIndependently()
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stub = new TestTransport(async (req, token) =>
        {
            waiting.TrySetResult();
            await release.Task.WaitAsync(token);
            return Ok(req.RequestUri!.AbsolutePath == "/v1/token" ? Issue : """{"ticket":"ticket","expires_in":7200}""");
        });
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var first = client.GetJsApiTicketAsync(stop.Token);
        await waiting.Task.WaitAsync(Ct);
        var others = Enumerable.Range(0, 32).Select(_ => client.GetJsApiTicketAsync(Ct)).ToArray();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        release.SetResult();
        Assert.All(await Task.WhenAll(others), t => Assert.Equal("ticket", t));
        Assert.Equal(["/v1/token", "/js/ticket/get"], stub.Requests.Select(x => x.AbsolutePath));
        Assert.Contains("secret=private%2B%3D%26", stub.Requests.First().Query);
        Assert.Equal("?access_token=opaque%2B1%26b", stub.Requests.Last().Query);
    }

    [Fact]
    public async Task RenewedTokenDoesNotExtendTheOldRefreshWindow()
    {
        var clock = new ManualClock();
        var stub = Sequence(Issue, Renew, Renew, Issue);
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http, timeProvider: clock);
        await client.GetAccessTokenAsync(Ct);
        clock.Advance(TimeSpan.FromMinutes(114));
        Assert.Equal("opaque+1&b", await client.GetAccessTokenAsync(Ct));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("new-token", await client.GetAccessTokenAsync(Ct));
        clock.Advance(TimeSpan.FromDays(29));
        await client.GetAccessTokenAsync(Ct);
        clock.Advance(TimeSpan.FromHours(23));
        await client.GetAccessTokenAsync(Ct);
        Assert.Equal(["/v1/token", "/auth/autoRefreshToken", "/auth/autoRefreshToken", "/v1/token"],
            stub.Requests.Select(x => x.AbsolutePath));
        Assert.All(stub.Requests.Skip(1).Take(2), u => Assert.Equal("?refresh_token=long%2Flived%2B1", u.Query));
    }

    [Theory]
    [InlineData(40402)]
    [InlineData(40030)]
    [InlineData(42002)]
    public async Task ExplicitRefreshRejectionAllowsOneIssue(int code)
    {
        var clock = new ManualClock();
        var stub = Sequence(Issue, $$"""{"errcode":{{code}}}""", Renew);
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http, timeProvider: clock);
        await client.GetAccessTokenAsync(Ct);
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal("new-token", await client.GetAccessTokenAsync(Ct));
        Assert.Equal(3, stub.Requests.Count);
        Assert.Equal("/v1/token", stub.Requests.Last().AbsolutePath);
    }

    [Fact]
    public async Task TicketExpiresIndependentlyAndTheRenewalUsesTheCachedAccessToken()
    {
        var clock = new ManualClock();
        var stub = Sequence(Issue, """{"expires_in":100,"ticket":"one"}""", """{"expires_in":100,"ticket":"two"}""");
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http, timeProvider: clock);
        Assert.Equal("one", await client.GetJsApiTicketAsync(Ct));
        clock.Advance(TimeSpan.FromSeconds(81));
        Assert.Equal("two", await client.GetJsApiTicketAsync(Ct));
        Assert.Equal(3, stub.Requests.Count);
    }

    [Fact]
    public async Task ExpiredReadIsRetriedOnceButWriteIsNeverReplayed()
    {
        var stub = Sequence(Issue, """{"errcode":42001}""", Renew, """{"open_id":"x"}""",
            """{"code":42403}""", Issue, """{"open_id":"y"}""");
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http);
        Assert.Equal("x", await client.GetOpenIdAsync("one", Ct));
        var error = await Assert.ThrowsAsync<QingTuiException>(() =>
            client.SendTextMessageAsync(QingTuiRecipient.Single("x"), "test", Ct));
        Assert.Equal(42403, error.ErrorCode);
        Assert.Equal("y", await client.GetOpenIdAsync("two", Ct));
        Assert.Equal(7, stub.Requests.Count);
        Assert.Single(stub.Requests, u => u.AbsolutePath == "/v1/message/text/send/single");
    }

    [Fact]
    public async Task ADelayedRejectionCannotMakeAnotherRejectedTokenReusable()
    {
        var firstSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewals = 0;
        var writes = 0;
        var stub = new TestTransport(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/token")
                return Ok(Issue);
            if (request.RequestUri.AbsolutePath == "/auth/autoRefreshToken")
                return Ok(Interlocked.Increment(ref renewals) == 1 ? Renew
                    : """{"access_token":"third","expires_in":7200}""");
            if (Interlocked.Increment(ref writes) == 1)
            {
                firstSent.SetResult();
                await releaseFirst.Task.WaitAsync(token);
            }
            return Ok("""{"errcode":42001}""");
        });
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http);
        var target = QingTuiRecipient.Single("one");
        var slow = client.SendTextMessageAsync(target, "slow", Ct);
        await firstSent.Task.WaitAsync(Ct);
        try
        {
            await Assert.ThrowsAsync<QingTuiException>(() => client.SendTextMessageAsync(target, "first", Ct));
            await Assert.ThrowsAsync<QingTuiException>(() => client.SendTextMessageAsync(target, "second", Ct));
        }
        finally
        {
            releaseFirst.TrySetResult();
        }
        await Assert.ThrowsAsync<QingTuiException>(() => slow);
        Assert.Equal("third", await client.GetAccessTokenAsync(Ct));
        Assert.Equal(2, renewals);
        Assert.Equal(3, writes);
    }

    [Fact]
    public async Task SecondExpiredReadIsReportedWithoutLooping()
    {
        var stub = Sequence(Issue, """{"errcode":"42001"}""", Renew, """{"errcode":42001}""");
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http);
        var error = await Assert.ThrowsAsync<QingTuiException>(() => client.GetOpenIdAsync("one", Ct));
        Assert.Equal(42001, error.ErrorCode);
        Assert.Equal(4, stub.Requests.Count);
    }

    [Theory]
    [InlineData("""{"errcode":40401,"errmsg":"sensitive-raw-value"}""")]
    [InlineData("""{"access_token":"sensitive-raw-value","expires_in":0}""")]
    [InlineData("""{"code":0,"access_token":"sensitive-raw-value"}""")]
    [InlineData("""{"access_token":"","expires_in":1}""")]
    [InlineData("""{"code":"unknown"}""")]
    [InlineData("sensitive-raw-value")]
    public async Task InvalidCredentialsDoNotLeakOrSendBusinessRequests(string json)
    {
        var stub = Sequence(json);
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http);
        var error = await Assert.ThrowsAsync<QingTuiException>(() =>
            client.SendTextMessageAsync(QingTuiRecipient.AllFollowers(), "body", Ct));
        Assert.DoesNotContain("sensitive-raw-value", error.ToString());
        Assert.Equal("/v1/token", Assert.Single(stub.Requests).AbsolutePath);
    }

    [Fact]
    public async Task FailedRefreshDoesNotIssueOrSend()
    {
        var clock = new ManualClock();
        var stub = Sequence(Issue, """{"errcode":45101}""");
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http, timeProvider: clock);
        await client.GetAccessTokenAsync(Ct);
        clock.Advance(TimeSpan.FromHours(2));
        var error = await Assert.ThrowsAsync<QingTuiException>(() => client.GetOpenIdAsync("user", Ct));
        Assert.Equal(45101, error.ErrorCode);
        Assert.Equal(2, stub.Requests.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TransportFailuresAreSanitized(bool serverError)
    {
        var handler = new TestTransport((request, _) => serverError
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("sensitive") })
            : throw new HttpRequestException("sensitive: " + request.RequestUri));
        using var http = new HttpClient(handler);
        var client = new QingTuiClient(Options(), http);
        var error = await Assert.ThrowsAsync<QingTuiException>(() => client.GetAccessTokenAsync(Ct));
        Assert.Equal(QingTuiFailure.Transport, error.Failure);
        Assert.Equal(serverError ? HttpStatusCode.BadGateway : null, error.StatusCode);
        Assert.DoesNotContain("sensitive", error.ToString());
        Assert.DoesNotContain("private", error.ToString());
        Assert.Null(error.InnerException);
        Assert.Single(handler.Requests);
    }
}
