using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static ZStack.QingTui.Tests.TestTransport;

namespace ZStack.QingTui.Tests;

public sealed class WebIdentityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RedirectAndOneTimeLoginPreserveIdentityFieldsAndDoNotRequestAppToken()
    {
        var transport = Sequence("""
            {"openid":"o","username":"Jean","uid":"uid","userid":"u","domainid":"d","unionid":"union",
             "avatar":"pic","role":1,"is_app_manager":true,"is_domain_manager":false}
            """);
        using var http = new HttpClient(transport);
        var client = new QingTuiClient(Options(), http);
        const string redirect = "https://business.test/login?state=a%20b&session=1";
        Assert.Equal($"https://open.qingtui.com/v1/oauth2/authorize?appid=app&redirect_uri={Uri.EscapeDataString(redirect)}",
            client.GetAuthorizationUri(redirect).AbsoluteUri);
        var user = await client.GetLoginUserInfoAsync("a+b /和", Ct);
        Assert.Equal("o", user.OpenId);
        Assert.Equal("u", user.UserId);
        Assert.Equal("uid", user.Uid);
        Assert.Equal("union", user.UnionId);
        Assert.Equal("d", user.DomainId);
        Assert.True(user.IsAppManager);
        Assert.False(user.IsDomainManager);
        var request = Assert.Single(transport.Requests);
        Assert.Equal("/v1/oauth2/userinfo", request.AbsolutePath);
        Assert.Contains("qt_code=a%2Bb%20%2F%E5%92%8C", request.Query);
        Assert.DoesNotContain("access_token", request.Query);
    }

    [Theory]
    [InlineData("""{"errcode":42001}""")]
    [InlineData("""{"errcode":40029}""")]
    [InlineData("""{"openid":null}""")]
    [InlineData("""{"userid":"missing-openid"}""")]
    public async Task LoginDoesNotReplayCodesOrAcceptIncompleteResponses(string response)
    {
        var stub = Sequence(response);
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http);
        await Assert.ThrowsAsync<QingTuiException>(() => client.GetLoginUserInfoAsync("q", Ct));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task JsSignatureUsesOriginalEscapesQueryAndMilliseconds()
    {
        var clock = new ManualClock();
        var stub = Sequence(Issue, """{"ticket":"top-secret","expires_in":7200}""");
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http, timeProvider: clock);
        const string original = "https://business.test/Case/p%2fa?u=1+2&u=%23&v=中文";
        var signed = await client.GetJsSignatureAsync(original + "#not-signed?foo=true", Ct);
        Assert.Equal(clock.GetUtcNow().ToUnixTimeMilliseconds(), signed.Timestamp);
        Assert.Equal("app", signed.AppId);
        var source = $"jsapi_ticket=top-secret&noncestr={signed.NonceStr}&timestamp={signed.Timestamp}&url={original}";
        var expected = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(source)));
        Assert.Equal(expected, signed.Signature);
        Assert.DoesNotContain("top-secret", JsonSerializer.Serialize(signed));
        var another = await client.GetJsSignatureAsync(original, Ct);
        Assert.NotEqual(another.NonceStr, signed.NonceStr);
        Assert.Equal(2, stub.Requests.Count);
    }

    [Theory]
    [InlineData("http://business.test/")]
    [InlineData("https://business.test.evil.test/login")]
    [InlineData("https://evil@business.test/login")]
    [InlineData("https://business.test:4040/login")]
    [InlineData("https://business.test/\r\n")]
    [InlineData("https://business.test\\@other.test")]
    [InlineData("/relative")]
    public async Task UntrustedUrlsAreRejectedBeforeAnyCall(string url)
    {
        var stub = Sequence();
        using var http = new HttpClient(stub);
        var client = new QingTuiClient(Options(), http);
        Assert.Throws<ArgumentException>(() => client.GetAuthorizationUri(url));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetJsSignatureAsync(url, Ct));
        var qr = new QingTuiQrClient(http, "client", "secret", ["https://business.test"]);
        Assert.Throws<ArgumentException>(() => qr.GetLoginUri(url));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task QrLoginRotatesBothCredentialsAndPreventsCrossApplicationUse()
    {
        var stub = Sequence(
            """{"open_id":"o","access_token":"one","refresh_token":"r+1"}""",
            """{"open_id":"o","access_token":"two","refresh_token":"r2"}""",
            """{"name":"User","avatar":"pic"}""",
            """{"open_id":"wrong","access_token":"x","refresh_token":"r3"}""");
        using var http = new HttpClient(stub);
        var qr = new QingTuiQrClient(http, "c", "s", ["https://business.test"]);
        var other = new QingTuiQrClient(http, "c2", "s", []);
        Assert.Equal("https://open.qingtui.cn/pages/oauth/qrcode?client_id=c&redirect_uri=https%3A%2F%2Fbusiness.test%2Fcb",
            qr.GetLoginUri("https://business.test/cb").AbsoluteUri);
        var first = await qr.ExchangeAsync("code/a", Ct);
        await Assert.ThrowsAsync<ArgumentException>(() => other.GetUserAsync(first, Ct));
        var next = await qr.RefreshAsync(first, Ct);
        Assert.Equal("r2", next.RefreshToken);
        Assert.Equal("two", next.AccessToken);
        var user = await qr.GetUserAsync(next, Ct);
        Assert.Equal("User", user.Name);
        Assert.Equal("pic", user.Avatar);
        await Assert.ThrowsAsync<QingTuiException>(() => qr.RefreshAsync(next, Ct));
        Assert.Equal(["/oauth/token?client_id=c&secret=s&code=code%2Fa", "/oauth/token/refresh?refresh_token=r%2B1",
            "/oauth/user/info?client_id=c&open_id=o&access_token=two", "/oauth/token/refresh?refresh_token=r2"],
            stub.Requests.Select(uri => uri.PathAndQuery));
    }
}
