using System.Text;
using Microsoft.Extensions.DependencyInjection;
using ZStack.Caching;
using static ZStack.QingTui.Tests.TestTransport;

namespace ZStack.QingTui.Tests;

public sealed class CredentialCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CustomStoreTakesPrecedenceOverHostMemoryCache()
    {
        using var first = new ServiceCollection().AddZStackQingTui(o => o.Clients.Add(Options())).BuildServiceProvider();
        var custom = first.GetRequiredService<IQingTuiCredentialStore>();
        var stub = Sequence(Issue);
        using var http = new HttpClient(stub);
        using var host = new ServiceCollection().AddZStackMemoryCache().AddSingleton(custom)
            .AddZStackQingTui(o => o.Clients.Add(Options()), _ => http)
            .BuildServiceProvider();
        var client = host.GetRequiredService<IQingTuiClientService>().Get("app");
        Assert.Equal("opaque+1&b", await client.GetAccessTokenAsync(Ct));
        Assert.Equal("opaque+1&b", await new QingTuiClient(Options(), http, custom).GetAccessTokenAsync(Ct));
        Assert.Single(stub.Requests);
        Assert.Empty(await host.GetRequiredService<IZStackCache>().SearchKeysAsync("*", cancellationToken: Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MemoryCacheStoresIndependentEncryptedSnapshotsInEitherRegistrationOrder(bool cacheFirst)
    {
        var stub = Sequence(Issue, """{"ticket":"private-ticket","expires_in":3600}""",
            """{"ticket":"replacement","expires_in":3600}""");
        using var http = new HttpClient(stub);
        var services = new ServiceCollection();
        if (cacheFirst) RegisterCache();
        services.AddZStackQingTui(o => o.Clients.Add(Options("private-app")), _ => http);
        if (!cacheFirst) RegisterCache();
        using var host = services.BuildServiceProvider();
        using var other = services.BuildServiceProvider();
        var app = host.GetRequiredService<IQingTuiClientService>().Get("private-app");
        var cache = host.GetRequiredService<IZStackCache>();
        Assert.Empty(await cache.SearchKeysAsync("*", cancellationToken: Ct));
        Assert.Equal("private-ticket", await app.GetJsApiTicketAsync(Ct));
        var names = await cache.SearchKeysAsync("qt:*", cancellationToken: Ct);
        Assert.Equal(2, names.Count);
        Assert.Empty(await other.GetRequiredService<IZStackCache>().SearchKeysAsync("*", cancellationToken: Ct));

        foreach (var name in names)
        {
            var entry = await cache.GetAsync<byte[]>(name, Ct);
            Assert.True(entry.Found);
            Assert.NotNull(entry.Value);
            var contents = name + Encoding.UTF8.GetString(entry.Value);
            Assert.DoesNotContain("private", contents);
            Assert.DoesNotContain("opaque+1&b", contents);
            Assert.DoesNotContain("long/lived+1", contents);
            Assert.True(entry.TimeToLive > (name.EndsWith(":access", StringComparison.Ordinal)
                ? TimeSpan.FromDays(29) : TimeSpan.FromMinutes(59)));
        }
        var ticket = Assert.Single(names, n => n.EndsWith(":ticket", StringComparison.Ordinal));
        await cache.RemoveAsync(ticket, Ct);
        Assert.Equal("replacement", await app.GetJsApiTicketAsync(Ct));
        Assert.Equal(["/v1/token", "/js/ticket/get", "/js/ticket/get"], stub.Requests.Select(r => r.AbsolutePath));

        void RegisterCache() => services.AddZStackMemoryCache(configure: o =>
        {
            o.LifetimeSeconds = 1;
            o.SlidingSeconds = 1;
        });
    }

    [Fact]
    public async Task FailedRenewalPreservesTheSnapshotAndSuccessfulRenewalPreservesTheRefreshDeadline()
    {
        var clock = new ManualClock();
        var stub = Sequence(Issue, """{"errcode":45101}""", Renew);
        using var http = new HttpClient(stub);
        using var host = new ServiceCollection()
            .AddSingleton<TimeProvider>(clock)
            .AddZStackMemoryCache()
            .AddZStackQingTui(o => o.Clients.Add(Options()), _ => http)
            .BuildServiceProvider();
        var app = host.GetRequiredService<IQingTuiClientService>().Get("app");
        var cache = host.GetRequiredService<IZStackCache>();
        await app.GetAccessTokenAsync(Ct);
        var name = Assert.Single(await cache.SearchKeysAsync("qt:*", cancellationToken: Ct));
        var before = await cache.GetAsync<byte[]>(name, Ct);
        clock.Advance(TimeSpan.FromDays(12));
        var failure = await Assert.ThrowsAsync<QingTuiException>(() => app.GetOpenIdAsync("user", Ct));
        Assert.Equal(45101, failure.ErrorCode);
        Assert.Equal(before.Value, (await cache.GetAsync<byte[]>(name, Ct)).Value);
        Assert.Equal("new-token", await app.GetAccessTokenAsync(Ct));
        var after = await cache.GetAsync<byte[]>(name, Ct);
        Assert.InRange(after.TimeToLive!.Value, TimeSpan.FromDays(18) - TimeSpan.FromMinutes(1), TimeSpan.FromDays(18));
        Assert.Equal(["/v1/token", "/auth/autoRefreshToken", "/auth/autoRefreshToken"], stub.Requests.Select(r => r.AbsolutePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubstitutedOrDamagedCiphertextStopsBeforeAnyBusinessRequest(bool substitute)
    {
        var stub = Sequence(Issue, """{"access_token":"other","expires_in":3600}""");
        using var http = new HttpClient(stub);
        using var host = new ServiceCollection().AddZStackMemoryCache()
            .AddZStackQingTui(o => o.Clients.AddRange([Options("a"), Options("b")]), _ => http)
            .BuildServiceProvider();
        var pool = host.GetRequiredService<IQingTuiClientService>();
        var cache = host.GetRequiredService<IZStackCache>();
        await pool.Get("a").GetAccessTokenAsync(Ct);
        var first = Assert.Single(await cache.SearchKeysAsync("qt:*", cancellationToken: Ct));
        await pool.Get("b").GetAccessTokenAsync(Ct);
        var second = Assert.Single(await cache.SearchKeysAsync("qt:*", cancellationToken: Ct), k => k != first);
        var bytes = substitute ? (await cache.GetAsync<byte[]>(second, Ct)).Value! : new byte[8];
        await cache.SetAsync(first, bytes, cancellationToken: Ct);

        var failure = await Assert.ThrowsAsync<QingTuiException>(() => pool.Get("a").GetOpenIdAsync("member", Ct));
        Assert.Equal(QingTuiFailure.Credentials, failure.Failure);
        Assert.Null(failure.InnerException);
        Assert.DoesNotContain(first, failure.ToString());
        Assert.Equal("other", await pool.Get("b").GetAccessTokenAsync(Ct));
        Assert.Equal(2, stub.Requests.Count);
    }

    [Fact]
    public async Task ClientsSharingTheStoreCoordinatePerKeyAndSeparateSecretsAndHosts()
    {
        var stub = new TestTransport(async (_, token) =>
        {
            await Task.Delay(20, token);
            return Ok(Issue);
        });
        using var http = new HttpClient(stub);
        using var host = new ServiceCollection().AddZStackMemoryCache()
            .AddZStackQingTui(o => o.Clients.Add(Options()), _ => http)
            .BuildServiceProvider();
        var store = host.GetRequiredService<IQingTuiCredentialStore>();
        var readers = Enumerable.Range(0, 12).Select(_ => new QingTuiClient(Options(), http, store).GetAccessTokenAsync(Ct));
        Assert.All(await Task.WhenAll(readers), token => Assert.Equal("opaque+1&b", token));
        Assert.Single(stub.Requests);
        var rotated = Options();
        rotated.Secret = "new-private";
        var moved = Options();
        moved.Host = "https://other.invalid";
        await new QingTuiClient(rotated, http, store).GetAccessTokenAsync(Ct);
        await new QingTuiClient(moved, http, store).GetAccessTokenAsync(Ct);
        Assert.Equal(3, stub.Requests.Count);
    }
}
