using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using ZStack.Caching.Redis;

namespace ZStack.Caching.Tests;

public sealed class BackendTests
{
    private const string Variable = "ZSTACK_TEST_CACHE_REDIS_PORT";
    private const string ClusterVariable = "ZSTACK_TEST_CACHE_REDIS_CLUSTER_PORT";
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static string Prefix() => "tests-" + Guid.NewGuid().ToString("N");

    private static string Connection(bool cluster = false)
    {
        var input = Environment.GetEnvironmentVariable(cluster ? ClusterVariable : Variable);
        if (!int.TryParse(input, out var port) || port is < 1 or > 65535)
        {
            throw new InvalidOperationException("请指定本机专用 Redis 的端口号。");
        }
        return $"127.0.0.1:{port},defaultDatabase={(cluster ? 0 : 11)},connectRetry=1,connectTimeout=3000";
    }

    public static TheoryData<string> Backends()
    {
        var cases = new TheoryData<string> { "memory" };
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
        {
            cases.Add("redis");
        }
        return cases;
    }

    public static TheoryData<string> SearchBackends()
    {
        var cases = Backends();
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ClusterVariable)))
        {
            cases.Add("redis-cluster");
        }
        return cases;
    }

    private static ServiceProvider Host(string backend, string prefix) =>
        (backend == "memory" ? new ServiceCollection().AddZStackMemoryCache(configure: o => o.Prefix = prefix)
            : new ServiceCollection().AddZStackRedisCache(Connection(backend == "redis-cluster"),
                configure: o => o.Prefix = prefix))
            .BuildServiceProvider();

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task RedisLeaseIsExclusiveAndOnlyTheCurrentOwnerCanPublish(string backend)
    {
        var prefix = Prefix();
        using var first = Host(backend, prefix);
        var cache = first.GetService<RedisLeaseCache>();
        if (backend == "memory")
        {
            Assert.Null(cache);
            return;
        }
        Assert.NotNull(cache);
        using var second = Host(backend, prefix);
        var other = second.GetRequiredService<RedisLeaseCache>();
        const string key = "record:{one}";
        var ttl = TimeSpan.FromMinutes(1);
        await using var owner = await cache.TryAcquireAsync(key, ttl, Token);
        Assert.NotNull(owner);
        Assert.Null(await other.TryAcquireAsync(key, ttl, Token));
        Assert.Null(await other.GetAsync(key, Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            owner.TryPublishAsync([0], ttl, new CancellationToken(true)));
        Assert.True(await owner.TryPublishAsync([1], ttl, Token));

        await using var next = await other.TryAcquireAsync(key, ttl, Token);
        Assert.NotNull(next);
        Assert.False(await owner.TryPublishAsync([0], ttl, Token));
        Assert.Equal(new byte[] { 1 }, await other.GetAsync(key, Token));
        Assert.True(await next.TryPublishAsync([2], ttl, Token));
        Assert.Equal(new byte[] { 2 }, await cache.GetAsync(key, Token));
        Assert.Empty(await first.GetRequiredService<IZStackCache>().SearchKeysAsync("*", cancellationToken: Token));
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task RoundTripDistinguishesNullDefaultAndMissing(string backend)
    {
        using var provider = Host(backend, Prefix());
        var cache = provider.GetRequiredService<IZStackCache>();
        const string key = "客户:订单:*{1}🚀";
        var missing = await cache.GetAsync<int>(key, Token);
        Assert.False(missing.Found);
        Assert.Null(missing.TimeToLive);
        await cache.SetAsync(key, 0, cancellationToken: Token);
        var zero = await cache.GetAsync<int>(key, Token);
        Assert.True(zero.Found);
        Assert.Equal(0, zero.Value);
        await cache.SetAsync<string?>(key, null, cancellationToken: Token);
        var empty = await cache.GetAsync<string?>(key, Token);
        Assert.True(empty.Found);
        Assert.Null(empty.Value);
        Assert.Null(await cache.GetOrCreateAsync<string?>(key, _ => throw new InvalidOperationException(), cancellationToken: Token));
        await cache.RemoveAsync(key, Token);
        await cache.RemoveAsync(key, Token);
        Assert.False((await cache.GetAsync<string>(key, Token)).Found);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task JsonSnapshotsAreIndependentAndConversionErrorsAreNotMisses(string backend)
    {
        using var provider = Host(backend, Prefix());
        var cache = provider.GetRequiredService<IZStackCache>();
        var value = new[] { "private-data" };
        await cache.SetAsync("a:b", value, cancellationToken: Token);
        value[0] = "modified";
        var read = await cache.GetAsync<string[]>("a:b", Token);
        Assert.Equal("private-data", read.Value![0]);
        read.Value[0] = "changed";
        Assert.Equal("private-data", (await cache.GetAsync<string[]>("a:b", Token)).Value![0]);
        Assert.False((await cache.GetAsync<string[]>("a:B", Token)).Found);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            cache.GetOrCreateAsync("a:b", _ => Task.FromResult(123), cancellationToken: Token));
        Assert.DoesNotContain("private-data", error.ToString());
        await cache.RemoveAsync("a:b", Token);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task ExpirationSlidesOnHitButNeverBeyondLifetime(string backend)
    {
        using var provider = Host(backend, Prefix());
        var cache = provider.GetRequiredService<IZStackCache>();
        // Windows 与容器时钟可能短时漂移。用后端自身不滑动的倒计时确定采样点。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var lifetime = TimeSpan.FromSeconds(30);
        async Task WaitUntilAsync(int elapsed)
        {
            var threshold = lifetime - TimeSpan.FromMilliseconds(elapsed);
            while ((await cache.GetAsync<int>("clock", timeout.Token)).TimeToLive > threshold)
            {
                await Task.Delay(50, timeout.Token);
            }
        }

        var sliding = new CacheExpiration(TimeSpan.FromMilliseconds(3500), TimeSpan.FromMilliseconds(2000));
        await cache.SetAsync("active", 1, sliding, Token);
        await cache.SetAsync("idle", 1, sliding, Token);
        await cache.SetAsync("fixed", 1, new CacheExpiration(TimeSpan.FromMilliseconds(2000)), Token);
        await cache.SetAsync("clock", 1, new CacheExpiration(lifetime), Token);
        await WaitUntilAsync(1250);
        Assert.Contains("idle", await cache.SearchKeysAsync("i*", cancellationToken: Token));
        Assert.Contains("idle", await cache.SearchKeysAsync("idle", cancellationToken: Token));
        var renewed = await cache.GetAsync<int>("active", Token);
        Assert.True(renewed.Found);
        Assert.InRange(renewed.TimeToLive!.Value.TotalMilliseconds, 1500, 2000);
        Assert.True((await cache.GetAsync<int>("fixed", Token)).Found);
        await WaitUntilAsync(2450);
        var remaining = await cache.SearchKeysAsync("*", cancellationToken: Token);
        Assert.DoesNotContain("idle", remaining);
        Assert.DoesNotContain("fixed", remaining);
        Assert.Contains("active", remaining);
        Assert.False((await cache.GetAsync<int>("idle", Token)).Found);
        Assert.False((await cache.GetAsync<int>("fixed", Token)).Found);
        var capped = await cache.GetAsync<int>("active", Token);
        Assert.True(capped.Found);
        Assert.InRange(capped.TimeToLive!.Value.TotalMilliseconds, 1, 1150);
        await WaitUntilAsync(3600);
        Assert.False((await cache.GetAsync<int>("active", Token)).Found);
        await cache.RemoveAsync("clock", Token);
    }

    [Theory]
    [MemberData(nameof(SearchBackends))]
    public async Task SearchMatchesWholeBusinessKeysAndEscapesLiterals(string backend)
    {
        var prefix = Prefix();
        using var first = Host(backend, prefix);
        using var other = Host(backend, prefix + "2");
        var cache = first.GetRequiredService<IZStackCache>();
        var foreign = other.GetRequiredService<IZStackCache>();
        string[] names = ["order:", "order:1", "order:10", "Order:1", "preorder:1", "order:茶", "order:🚀",
            "order:子项", "order:1:state", "order:1.state", "order:[4]+(x)", "order:*", "order:?",
            @"order:\", "order:*:literal", "line\nbreak", "茶🚀:甲", @"a\b:1", "?:x", "x.+[a]"];
        foreach (var name in names)
        {
            await cache.SetAsync(name, 1, cancellationToken: Token);
        }
        await foreign.SetAsync("order:other", 1, cancellationToken: Token);

        async Task Check(string pattern, params string[] expected)
        {
            var actual = await cache.SearchKeysAsync(pattern, cancellationToken: Token);
            Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
        }

        await Check("*", names);
        await Check("order:*", names.Where(k => k.StartsWith("order:", StringComparison.Ordinal)).ToArray());
        await Check("order:1", "order:1");
        await Check("order:*?项", "order:子项");
        await Check("order:*:s?ate", "order:1:state");
        await Check(@"*:\?", "order:?");
        await Check("*🚀", "order:🚀");
        await Check("order:*\\*:*", "order:*:literal");
        await Check("order:?", "order:1", "order:茶", "order:🚀", "order:*", "order:?", @"order:\");
        await Check("order:??", "order:10", "order:子项");
        await Check("order:*1*ate", "order:1:state", "order:1.state");
        await Check("**:1.st*", "order:1.state");
        await Check("order:[4]+(*)", "order:[4]+(x)");
        await Check(@"order:\*", "order:*");
        await Check(@"order:\*:*", "order:*:literal");
        await Check(@"order:\?", "order:?");
        await Check(@"order:\\", @"order:\");
        await Check("line?break", "line\nbreak");
        await Check("茶🚀:?", "茶🚀:甲");
        await Check(@"a\\b:*", @"a\b:1");
        await Check(@"\?:*", "?:x");
        await Check("x.+[a]", "x.+[a]");
        await Check("missing:*");
        await cache.RemoveAsync("order:1", Token);
        await Check("order:1");
        await Check("order:1*", "order:10", "order:1:state", "order:1.state");
    }

    [Theory]
    [MemberData(nameof(SearchBackends))]
    public async Task SearchHonorsLimitAndFollowsAllCursors(string backend)
    {
        if (backend == "redis-cluster")
        {
            using var connection = await ConnectionMultiplexer.ConnectAsync(Connection(true)).WaitAsync(Token);
            var primaries = connection.GetServers().Count(s => s.ServerType == ServerType.Cluster && !s.IsReplica);
            Assert.True(primaries >= 2, "集群联调至少需要两个本机主节点。");
        }
        using var host = Host(backend, Prefix());
        var cache = host.GetRequiredService<IZStackCache>();
        var names = Enumerable.Range(0, 1000).Select(i => $"item:{i:D3}").ToArray();
        await Task.WhenAll(names.Select(name => cache.SetAsync(name, name, cancellationToken: Token)));
        Assert.Equal(100, (await cache.SearchKeysAsync("item:*", cancellationToken: Token)).Count);
        var limited = await cache.SearchKeysAsync("item:*", 7, Token);
        Assert.Equal(7, limited.Distinct(StringComparer.Ordinal).Count());
        var all = await cache.SearchKeysAsync("item:???", names.Length + 1, Token);
        Assert.Equal(names, all.Order(StringComparer.Ordinal));
        Assert.Equal("item:999", Assert.Single(await cache.SearchKeysAsync("item:*999", 1, Token)));
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task NamespaceAndConnectionOwnership(string backend)
    {
        var prefix = Prefix();
        using var first = Host(backend, prefix);
        using var other = Host(backend, prefix + "2");
        var cache = first.GetRequiredService<IZStackCache>();
        const string key = "customer:123";
        await cache.SetAsync(key, "hello", cancellationToken: Token);
        Assert.False((await other.GetRequiredService<IZStackCache>().GetAsync<string>(key, Token)).Found);
        if (backend == "memory")
        {
            using var local = Host(backend, prefix);
            Assert.False((await local.GetRequiredService<IZStackCache>().GetAsync<string>(key, Token)).Found);
            return;
        }

        using var connection = await ConnectionMultiplexer.ConnectAsync(Connection()).WaitAsync(Token);
        var db = connection.GetDatabase(11);
        var name = $"{prefix}:{key}";
        Assert.False(await connection.GetDatabase(0).KeyExistsAsync(name));
        Assert.Equal("\"hello\"", (string?)await db.HashGetAsync(name, "json"));
        Assert.NotNull(await db.KeyTimeToLiveAsync(name));
        using (var shared = new ServiceCollection().AddSingleton<IConnectionMultiplexer>(connection)
            .AddZStackRedisCache(configure: o => o.Prefix = prefix).BuildServiceProvider())
        {
            var second = shared.GetRequiredService<IZStackCache>();
            Assert.Equal(key, Assert.Single(await second.SearchKeysAsync("customer:*", cancellationToken: Token)));
            Assert.Equal("hello", (await second.GetAsync<string>(key, Token)).Value);
            await second.SetAsync(key, "next", cancellationToken: Token);
            Assert.Equal("next", (await cache.GetAsync<string>(key, Token)).Value);
        }
        Assert.True(connection.IsConnected);
        await db.HashSetAsync(name, "json", "{private-data");
        Assert.Equal(key, Assert.Single(await cache.SearchKeysAsync("*", cancellationToken: Token)));
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.GetAsync<string>(key, Token));
        await cache.SetAsync(key, "repaired", new CacheExpiration(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(10)), Token);
        Assert.Equal(TimeSpan.FromSeconds(10), (await cache.GetAsync<string>(key, Token)).TimeToLive);
        await cache.SetAsync(key, "fixed", new CacheExpiration(TimeSpan.FromSeconds(60)), Token);
        Assert.InRange((await cache.GetAsync<string>(key, Token)).TimeToLive!.Value.TotalSeconds, 50, 60);
        await db.HashDeleteAsync(name, "idle");
        await Assert.ThrowsAsync<RedisServerException>(() => cache.GetAsync<string>(key, Token));
        await cache.RemoveAsync(key, Token);
        Assert.False(await db.KeyExistsAsync(name));
    }
}
