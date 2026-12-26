using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using ZStack.Caching.Redis;

namespace ZStack.Caching.Tests;

public sealed class RegistrationTests
{
    private static IConfigurationSection Section(string name, string value) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Cache:" + name] = value
        }).Build().GetSection("Cache");

    [Theory]
    [InlineData("CacheType", "Redis")]
    [InlineData("CacheType", "unknown")]
    [InlineData("Redis:Password", "private-data")]
    [InlineData("Prefix", "")]
    [InlineData("Prefix", "a:b")]
    [InlineData("Prefix", "{x}")]
    [InlineData("SlidingSeconds", "301")]
    [InlineData("SlidingSeconds", "0")]
    [InlineData("LifetimeSeconds", "-1")]
    [InlineData("LifetimeSeconds", "0")]
    [InlineData("LifetimeSeconds", "31536001")]
    [InlineData("LifetimeSeconds", "private-data")]
    public void RejectsBadConfigurationWithoutEchoingValues(string option, string value)
    {
        var services = new ServiceCollection();
        var error = Assert.ThrowsAny<ArgumentException>(() => services.AddZStackMemoryCache(Section(option, value)));
        Assert.DoesNotContain("private-data", error.ToString());
        Assert.Empty(services);
    }

    [Fact]
    public void HostsChooseExactlyOneBackendAndRedisRequiresANamespace()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => services.AddZStackRedisCache("localhost"));
        Assert.Empty(services);
        services.AddZStackMemoryCache(Section("cachetype", "MEMORY"));
        Assert.Throws<InvalidOperationException>(() => services.AddZStackMemoryCache());
        Assert.Throws<InvalidOperationException>(() => services.AddZStackRedisCache("localhost", Section("Prefix", "app")));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IConnectionMultiplexer));
    }

    [Theory]
    [InlineData("password=private-data")]
    [InlineData("localhost,unknown=private-data")]
    [InlineData("localhost,defaultDatabase=-1,password=private-data")]
    [InlineData("localhost,connectTimeout=private-data")]
    public void InvalidConnectionStringsFailClosed(string connection)
    {
        var error = Assert.ThrowsAny<ArgumentException>(() =>
            new ServiceCollection().AddZStackRedisCache(connection, Section("Prefix", "app")));
        Assert.DoesNotContain("private-data", error.ToString());
    }

    [Fact]
    public async Task PrivateConnectionIsLazyAndDoesNotRegisterDefaultRedis()
    {
        using var provider = new ServiceCollection()
            .AddZStackRedisCache("127.0.0.1:1", Section("Prefix", "app"))
            .BuildServiceProvider();
        Assert.Null(provider.GetService<IConnectionMultiplexer>());
        var cache = provider.GetRequiredService<IZStackCache>();
        Assert.False(cache.IsMemoryCache());
        var binary = provider.GetRequiredService<RedisLeaseCache>();
        Assert.Equal("~app:record:{1}", binary.GetStorageKey("record:{1}"));
        Assert.Throws<ArgumentException>(() => binary.GetStorageKey("record"));
        Assert.Throws<ArgumentException>(() => binary.GetStorageKey("record:{}"));
        Assert.Throws<ArgumentException>(() => binary.GetStorageKey("record:{1}:lock"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            binary.GetAsync("record:{1}", new CancellationToken(true)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            binary.TryAcquireAsync("record:{1}", TimeSpan.FromMinutes(1), new CancellationToken(true)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            binary.TryAcquireAsync("record:{1}", TimeSpan.Zero, TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetAsync<int>("x", new CancellationToken(true)));
    }

    [Fact]
    public async Task InvalidSearchAndCancellationFailBeforeConnecting()
    {
        using var provider = new ServiceCollection().AddZStackRedisCache(Section("Prefix", "app")).BuildServiceProvider();
        var cache = provider.GetRequiredService<IZStackCache>();
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.SearchKeysAsync("", cancellationToken: ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.SearchKeysAsync(" ", cancellationToken: ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.SearchKeysAsync("\ud800", cancellationToken: ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => cache.SearchKeysAsync("*", 0, ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => cache.SearchKeysAsync("*", -1, ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.SearchKeysAsync("*", cancellationToken: new CancellationToken(true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.SearchKeysAsync("*", cancellationToken: ct));
    }

    [Fact]
    public async Task MissingSharedConnectionIsAnError()
    {
        using var provider = new ServiceCollection().AddZStackRedisCache(Section("Prefix", "app")).BuildServiceProvider();
        var cache = provider.GetRequiredService<IZStackCache>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetAsync<int>("x", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MemoryHostsDoNotShareStateOrReplaceHostCaches()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection().AddMemoryCache().AddZStackMemoryCache();
        using var first = services.BuildServiceProvider();
        using var second = services.BuildServiceProvider();
        var cache = first.GetRequiredService<IZStackCache>();
        Assert.True(cache.IsMemoryCache());
        Assert.Null(first.GetService<RedisLeaseCache>());
        first.GetRequiredService<IMemoryCache>().Set("x", 123);
        await cache.SetAsync("x", 42, cancellationToken: ct);
        Assert.Equal(123, first.GetRequiredService<IMemoryCache>().Get<int>("x"));
        Assert.False((await second.GetRequiredService<IZStackCache>().GetAsync<int>("x", ct)).Found);
        var snapshot = await cache.GetAsync<int>("x", ct);
        Assert.Equal(42, snapshot.Value);
        Assert.InRange(snapshot.TimeToLive!.Value.TotalSeconds, 290, 300);
    }

    [Fact]
    public async Task ConfigurationAndSerializerAreCapturedOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var section = Section("LifetimeSeconds", "60");
        CacheOptions? captured = null;
        using var provider = new ServiceCollection().AddZStackMemoryCache(section, options =>
        {
            options.Json.Converters.Add(new JsonStringEnumConverter());
            options.SlidingSeconds = 15;
            captured = options;
        }).BuildServiceProvider();
        section["LifetimeSeconds"] = "1";
        captured!.Json.Converters.Clear();
        captured.SlidingSeconds = 5;
        var cache = provider.GetRequiredService<IZStackCache>();
        await cache.SetAsync("day", DayOfWeek.Saturday, cancellationToken: ct);
        var entry = await cache.GetAsync<string>("day", ct);
        Assert.Equal("Saturday", entry.Value);
        Assert.Equal(TimeSpan.FromSeconds(15), entry.TimeToLive);
    }
}
