using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ZStack.QingTui.Redis.Tests;

public sealed class CredentialStoreTests
{
    [Theory]
    [InlineData("", 32, -1)]
    [InlineData("dev{bad}", 32, -1)]
    [InlineData("dev", 0, -1)]
    [InlineData("dev", 31, -1)]
    [InlineData("dev", 32, -2)]
    public void InvalidSettingsFailBeforeConnecting(string prefix, int bytes, int database)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            new ServiceCollection().AddZStackQingTuiRedis(prefix, new byte[bytes], database));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingHostConnectionNeverFallsBackToMemory(bool redisFirst)
    {
        var services = new ServiceCollection();
        if (redisFirst)
            services.AddZStackQingTuiRedis("dev", new byte[32]);
        services.AddZStackQingTui(o => o.Clients.Add(new() { AppId = "a", Secret = "mock" }));
        if (!redisFirst)
            services.AddZStackQingTuiRedis("dev", new byte[32]);
        using var provider = services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IQingTuiClientService>());
    }

    public static TheoryData<string> Scenarios()
    {
        var cases = new TheoryData<string> { "local-only" };
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ZSTACK_TEST_QINGTUI_REDIS_PORT")))
        {
            cases.Add("redis-shared");
            cases.Add("redis-lock-loss");
            cases.Add("redis-encrypted");
            cases.Add("redis-rollback");
        }
        return cases;
    }

    private static int Port(string? input) => int.TryParse(input, out var port) && port is > 0 and <= 65535
        ? port : throw new InvalidOperationException("请指定本机专用 Redis 的端口号。");

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Integration(string scenario)
    {
        if (scenario == "local-only")
        {
            Assert.Throws<InvalidOperationException>(() => Port("example.com:6379"));
            Assert.Throws<InvalidOperationException>(() => Port("0"));
            Assert.Throws<InvalidOperationException>(() => Port("65536"));
            return;
        }

        var port = Port(Environment.GetEnvironmentVariable("ZSTACK_TEST_QINGTUI_REDIS_PORT"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var config = new ConfigurationOptions
        {
            EndPoints = { new IPEndPoint(IPAddress.Loopback, port) },
            ConnectRetry = 1,
            ConnectTimeout = 3000
        };
        using var first = await ConnectionMultiplexer.ConnectAsync(config).WaitAsync(ct);
        using var second = await ConnectionMultiplexer.ConnectAsync(config).WaitAsync(ct);
        var key = RandomNumberGenerator.GetBytes(32);
        var prefix = "zstack_test_qt:" + Guid.NewGuid().ToString("N");
        const int index = 12;
        var db = first.GetDatabase(index);
        var store = new RedisQingTuiCredentialStore(first, prefix, key, index);
        var valueName = prefix + ":qt:{record}";
        var lease = valueName + ":lock";
        var data = new QingTuiCredential
        {
            Version = "1",
            Value = "mock-sensitive-token",
            RefreshToken = "mock-refresh",
            RefreshAfter = DateTimeOffset.UtcNow.AddMinutes(1),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2),
            RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddMinutes(3)
        };
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "ZStack.QingTui" or "ZStack.QingTui.Redis",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue
        };
        ActivitySource.AddActivityListener(listener);

        if (scenario == "redis-shared")
        {
            var handler = new TokenHandler();
            using var http = new HttpClient(handler);
            using var hostA = Host(first);
            using var hostB = Host(second);
            var a = hostA.GetRequiredService<IQingTuiClientService>().Get("app");
            var b = hostB.GetRequiredService<IQingTuiClientService>().Get("app");
            var tickets = await Task.WhenAll(a.GetJsApiTicketAsync(ct), b.GetJsApiTicketAsync(ct));
            Assert.Equal(["ticket", "ticket"], tickets);
            Assert.Equal(1, handler.Access);
            Assert.Equal(1, handler.Tickets);
            var renewals = await Task.WhenAll(a.RefreshTokenAsync("old", ct), b.RefreshTokenAsync("old", ct));
            Assert.Equal(["new", "new"], renewals);
            Assert.Equal(1, handler.Renewals);
            Assert.Equal("new", await b.GetAccessTokenAsync(ct));
            Assert.Equal("ticket", await a.GetJsApiTicketAsync(ct));
            Assert.Equal(1, handler.Tickets);
            var stores = spans.Where(span => span.Source.Name == "ZStack.QingTui.Redis").ToArray();
            Assert.Equal(3, stores.Count(span => Equals("stored", span.GetTagItem("zstack.qingtui.redis.result"))));
            Assert.Contains(stores, span => Equals("hit", span.GetTagItem("zstack.qingtui.redis.result")));
            Assert.All(stores, span =>
            {
                Assert.Equal(ActivityStatusCode.Ok, span.Status);
                Assert.Contains(spans, parent => parent.OperationName == "QingTui.Credential" &&
                    parent.SpanId == span.ParentSpanId && parent.TraceId == span.TraceId);
            });

            ServiceProvider Host(IConnectionMultiplexer connection) => new ServiceCollection()
                .AddSingleton(connection)
                .AddZStackQingTui(o => o.Clients.Add(new() { AppId = "app", Secret = "fake" }), _ => http)
                .AddZStackQingTuiRedis(prefix, key, index).BuildServiceProvider();
        }
        else if (scenario == "redis-lock-loss")
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.GetOrUpdateAsync("record", _ => true, async (_, token) =>
                {
                    await db.StringSetAsync(lease, "other", TimeSpan.FromMinutes(1)).WaitAsync(token);
                    return data;
                }, ct));
            Assert.False(await db.KeyExistsAsync(valueName));
            Assert.Equal("other", (string?)await db.StringGetAsync(lease));
            var lost = Assert.Single(spans);
            Assert.Equal(ActivityStatusCode.Error, lost.Status);
            Assert.Equal("lock_lost", lost.GetTagItem("zstack.qingtui.redis.result"));
        }
        else if (scenario == "redis-encrypted")
        {
            await store.GetOrUpdateAsync("record", _ => true, (_, _) => Task.FromResult(data), ct);
            var bytes = (byte[]?)await db.StringGetAsync(valueName);
            Assert.NotNull(bytes);
            Assert.DoesNotContain(data.Value, Encoding.UTF8.GetString(bytes));
            Assert.DoesNotContain(data.RefreshToken, Encoding.UTF8.GetString(bytes));
            Assert.True(await db.KeyTimeToLiveAsync(valueName) > TimeSpan.FromMinutes(2));
            var wrong = new RedisQingTuiCredentialStore(second, prefix, RandomNumberGenerator.GetBytes(32), index);
            await Assert.ThrowsAnyAsync<CryptographicException>(() => wrong.GetOrUpdateAsync("record", _ => true,
                (_, _) => throw new InvalidOperationException(), ct));
            var actual = await store.GetOrUpdateAsync("record", _ => true, (_, _) => throw new InvalidOperationException(), ct);
            Assert.Equal(data.RefreshToken, actual.RefreshToken);
            Assert.Contains(spans, span => Equals("Encryption", span.GetTagItem("error.type")));
        }
        else
        {
            await store.GetOrUpdateAsync("record", _ => true, (_, _) => Task.FromResult(data), ct);
            await Assert.ThrowsAsync<IOException>(() => store.GetOrUpdateAsync("record", _ => false,
                (_, _) => throw new IOException(), ct));
            Assert.False(await db.KeyExistsAsync(lease));
            var actual = await store.GetOrUpdateAsync("record", _ => true, (_, _) => throw new InvalidOperationException(), ct);
            Assert.Equal(data.Value, actual.Value);
        }
        Assert.All(spans.Where(span => span.Source.Name == "ZStack.QingTui.Redis"), span =>
        {
            Assert.Equal("QingTui.Redis.GetOrUpdate", span.OperationName);
            Assert.Null(span.StatusDescription);
            Assert.Empty(span.Events);
            Assert.All(span.TagObjects, pair =>
            {
                Assert.True(pair.Key is "zstack.qingtui.redis.waited" or "zstack.qingtui.redis.result" or "error.type");
                var value = pair.Value?.ToString() ?? "";
                Assert.DoesNotContain(prefix, value);
                Assert.DoesNotContain(data.Value, value);
                Assert.DoesNotContain(data.RefreshToken, value);
            });
        });
    }

    private sealed class TokenHandler : HttpMessageHandler
    {
        public int Access;
        public int Tickets;
        public int Renewals;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var json = path switch
            {
                "/v1/token" when Interlocked.Increment(ref Access) == 1 =>
                    """{"access_token":"old","expires_in":7200,"refresh_token":"renew"}""",
                "/js/ticket/get" when Interlocked.Increment(ref Tickets) == 1 =>
                    """{"ticket":"ticket","expires_in":7200}""",
                "/auth/autoRefreshToken" when Interlocked.Increment(ref Renewals) == 1 =>
                    """{"access_token":"new","expires_in":7200}""",
                _ => throw new InvalidOperationException()
            };
            await Task.Delay(120, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }
}
