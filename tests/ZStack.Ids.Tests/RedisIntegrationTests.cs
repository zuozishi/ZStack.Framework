using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using ZStack.Ids.Redis;

namespace ZStack.Ids.Tests;

public sealed class RedisIntegrationTests
{
    private const string EndpointVariable = "ZSTACK_TEST_REDIS";
    private const string ChildVariable = "ZSTACK_IDS_TEST_CHILD";

    // 默认只验证缺连接时拒绝工作。显式提供临时 Redis 后，额外的实库用例会在报告中单独列出。
    public static TheoryData<string> Cases()
    {
        if (Environment.GetEnvironmentVariable(ChildVariable) is not null)
        {
            return ["child"];
        }

        var cases = new TheoryData<string> { "requires-explicit-connection" };
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EndpointVariable)))
        {
            cases.Add("redis-concurrent-acquisition");
            cases.Add("redis-release-and-expiry");
            cases.Add("redis-host-lifetime");
            cases.Add("redis-process-ownership-loss");
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Verify(string scenario)
    {
        if (scenario == "requires-explicit-connection")
        {
            using var missing = new ServiceCollection().AddZStackRedisIds(o => o.KeyPrefix = "test").BuildServiceProvider();
            Assert.Throws<InvalidOperationException>(() => missing.GetRequiredService<IIdGenerator>());
            return;
        }

        var input = Environment.GetEnvironmentVariable(EndpointVariable);
        if (string.IsNullOrEmpty(input) || !IPEndPoint.TryParse(input, out var endpoint) ||
            !IPAddress.IsLoopback(endpoint.Address) || endpoint.Port == 0)
        {
            throw new InvalidOperationException("Redis 测试需要显式提供用于测试的本机回环 IP 与端口。");
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        var token = stop.Token;
        var settings = new ConfigurationOptions
        {
            EndPoints = { endpoint },
            AbortOnConnectFail = true,
            ConnectRetry = 1,
            ConnectTimeout = 3000,
            AsyncTimeout = 3000
        };
        using var connection = await ConnectionMultiplexer.ConnectAsync(settings).WaitAsync(token);
        var prefix = Guid.NewGuid().ToString("N");
        switch (scenario)
        {
            case "redis-concurrent-acquisition":
                using (var other = await ConnectionMultiplexer.ConnectAsync(settings).WaitAsync(token))
                {
                    await ConcurrentAcquisition(connection, other, prefix, token);
                }
                break;
            case "redis-release-and-expiry":
                await ReleaseAndExpiry(connection, prefix, token);
                break;
            case "redis-host-lifetime":
                await HostLifetime(connection, prefix, token);
                break;
            case "redis-process-ownership-loss":
                await OwnershipLoss(connection, prefix, token);
                break;
            case "child":
                var id = Guid.ParseExact(Environment.GetEnvironmentVariable(ChildVariable)!, "N");
                await CompetingProcess(connection, id.ToString("N"), token);
                break;
            default:
                Assert.Fail("未知测试。");
                break;
        }
    }

    private static RedisWorkerOptions Options(string prefix) => new()
    {
        KeyPrefix = "test:" + prefix,
        FirstWorkerId = 3,
        LastWorkerId = 3,
        RenewInterval = TimeSpan.FromMilliseconds(250)
    };

    private static string LeaseKey(string prefix) => $"zstack:ids:{{test:{prefix}}}:worker:3";

    private static async Task ConcurrentAcquisition(IConnectionMultiplexer one, IConnectionMultiplexer two,
        string prefix, CancellationToken ct)
    {
        // 无效纪元必须在写入布局和占用节点之前失败，正确的布局仍可使用同一前缀。
        var future = new SnowflakeOptions { Epoch = new DateTimeOffset(9999, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var invalid = new RedisWorkerStore(one, Options(prefix).Freeze(future));
        await Assert.ThrowsAsync<InvalidOperationException>(() => invalid.GrantAsync(3, "bad-epoch", false, ct));

        var a = new RedisWorkerStore(one, Options(prefix).Freeze(null));
        var b = new RedisWorkerStore(two, Options(prefix).Freeze(null));
        var attempts = Enumerable.Range(0, 24)
            .Select(i => (i % 2 == 0 ? a : b).GrantAsync(3, $"owner{i}", false, ct));
        var grants = await Task.WhenAll(attempts);
        Assert.Single(grants, value => value.HasValue);
        var owner = "owner" + Array.FindIndex(grants, grant => grant.HasValue);
        Assert.Null(await b.GrantAsync(3, "not-owner", true, ct));
        await b.ReleaseAsync(3, "not-owner", ct);
        Assert.NotNull(await a.GrantAsync(3, owner, true, ct));
        var wrong = new RedisWorkerStore(two, Options(prefix).Freeze(new SnowflakeOptions { SequenceBits = 11 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => wrong.GrantAsync(4, "other-layout", false, ct));
        await a.ReleaseAsync(3, owner, ct);
    }

    private static async Task ReleaseAndExpiry(IConnectionMultiplexer connection, string prefix, CancellationToken ct)
    {
        var options = Options(prefix);
        options.LeaseDuration = TimeSpan.FromMilliseconds(1500);
        options.ReuseDelay = TimeSpan.FromMilliseconds(500);
        var reservation = (long)(options.LeaseDuration + options.ReuseDelay).TotalMilliseconds;
        var store = new RedisWorkerStore(connection, options.Freeze(null));
        var db = connection.GetDatabase();

        // Redis 与测试进程可在不同虚拟机中。以服务端实际授予的时间戳判断保护期。
        async Task<long> AcquireAfterReservation(string owner)
        {
            while (true)
            {
                if (await store.GrantAsync(3, owner, false, ct) is { } granted)
                {
                    return granted;
                }
                await Task.Delay(50, ct);
            }
        }

        var first = await store.GrantAsync(3, "first", false, ct);
        Assert.NotNull(first);
        await store.ReleaseAsync(3, "first", ct);
        Assert.False(await db.KeyExistsAsync(LeaseKey(prefix)).WaitAsync(ct));
        Assert.Null(await store.GrantAsync(3, "too-early", false, ct));
        var second = await AcquireAfterReservation("next");
        Assert.True(second >= first + reservation);
        while (await db.KeyExistsAsync(LeaseKey(prefix)).WaitAsync(ct))
        {
            await Task.Delay(50, ct);
        }
        Assert.Null(await store.GrantAsync(3, "next", true, ct));
        var third = await AcquireAfterReservation("new-owner");
        Assert.True(third >= second + reservation);
        await store.ReleaseAsync(3, "next", ct);
        Assert.NotNull(await store.GrantAsync(3, "new-owner", true, ct));
        await store.ReleaseAsync(3, "new-owner", ct);
    }

    private static async Task HostLifetime(IConnectionMultiplexer connection, string prefix, CancellationToken ct)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddSingleton(connection);
        builder.Services.AddZStackRedisIds(o =>
        {
            o.KeyPrefix = "test:" + prefix;
            o.FirstWorkerId = 3;
            o.LastWorkerId = 3;
        });
        using var host = builder.Build();
        var ids = host.Services.GetRequiredService<IIdGenerator>();
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
        await host.StartAsync(ct);
        var first = ids.NextId();
        Assert.Equal(3, new SnowflakeOptions().Decode(first).WorkerId);
        // 使用默认租期，跨过首次有效期后同时核对所有者、预留时间上界和实际发号。
        var db = connection.GetDatabase();
        var state = $"zstack:ids:{{test:{prefix}}}:state";
        var owner = await db.StringGetAsync(LeaseKey(prefix)).WaitAsync(ct);
        var reserved = (long)await db.HashGetAsync(state, "3").WaitAsync(ct);
        Assert.True(owner.HasValue);
        Assert.True(reserved > 0);
        await Task.Delay(new RedisWorkerOptions().LeaseDuration + TimeSpan.FromMilliseconds(250), ct);
        Assert.Equal(owner, await db.StringGetAsync(LeaseKey(prefix)).WaitAsync(ct));
        Assert.True((long)await db.HashGetAsync(state, "3").WaitAsync(ct) > reserved);
        Assert.True(ids.NextId() > first);
        await host.StopAsync(ct);
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
        Assert.False(await connection.GetDatabase().KeyExistsAsync(LeaseKey(prefix)).WaitAsync(ct));
    }

    private static async Task OwnershipLoss(IConnectionMultiplexer connection, string prefix, CancellationToken ct)
    {
        using var ids = new RedisIdGenerator(connection, Options(prefix));
        await ids.StartAsync(ct);
        Assert.True(ids.NextId() > 0);
        var start = new ProcessStartInfo("dotnet")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList =
            {
                typeof(RedisIntegrationTests).Assembly.Location, "-method",
                typeof(RedisIntegrationTests).FullName + "." + nameof(Verify), "-noLogo"
            }
        };
        start.Environment[ChildVariable] = prefix;
        using var process = Process.Start(start)!;
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            Assert.True(process.ExitCode == 0, (await stderr) + (await stdout));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }

        while (ids.WorkerId.HasValue)
        {
            await Task.Delay(20, ct);
        }
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
        await ids.StopAsync(ct);
        Assert.Equal("replacement", (string?)await connection.GetDatabase().StringGetAsync(LeaseKey(prefix)).WaitAsync(ct));
    }

    private static async Task CompetingProcess(IConnectionMultiplexer connection, string prefix, CancellationToken ct)
    {
        using var contender = new RedisIdGenerator(connection, Options(prefix));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => contender.StartAsync(ct));
        Assert.Contains("没有可租用", error.Message);
        // 只替换由当前父进程建立、随机前缀隔离的测试键，模拟租约所有者发生变化。
        Assert.True(await connection.GetDatabase().StringSetAsync(LeaseKey(prefix), "replacement",
            TimeSpan.FromSeconds(45), when: When.Exists).WaitAsync(ct));
    }
}
