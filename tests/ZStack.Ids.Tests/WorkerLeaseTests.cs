using Microsoft.Extensions.DependencyInjection;
using ZStack.Ids.Redis;

namespace ZStack.Ids.Tests;

public sealed class WorkerLeaseTests
{
    private static readonly DateTimeOffset Server = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("")]
    [InlineData("{prefix}")]
    [InlineData("app production")]
    public void RejectsUnsafeKeyPrefix(string prefix) =>
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddZStackRedisIds(o => o.KeyPrefix = prefix));

    [Fact]
    public void RejectsInvalidWorkerRangesAndTiming()
    {
        var options = new RedisWorkerOptions { KeyPrefix = "test" };
        options.FirstWorkerId = -1;
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Freeze(null));
        options.FirstWorkerId = 1;
        options.LastWorkerId = 0;
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Freeze(null));
        options.LastWorkerId = 16;
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Freeze(new SnowflakeOptions { WorkerIdBits = 4 }));
        options.LeaseDuration = TimeSpan.FromSeconds(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Freeze(null));
        options.RenewInterval = TimeSpan.FromMilliseconds(300);
        options.ReuseDelay = TimeSpan.Zero;
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Freeze(null));
        options.ReuseDelay = TimeSpan.FromTicks(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Freeze(null));
        options.ReuseDelay = TimeSpan.FromSeconds(1);
        options.Database = -2;
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Freeze(null));
    }

    [Fact]
    public async Task UnavailableWorkersDoNotFallBackToAnUnleasedId()
    {
        var store = new TestStore { Grant = null };
        using var ids = new RedisIdGenerator(store, Policy(), TimeProvider.System);
        var ct = TestContext.Current.CancellationToken;
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
        await Assert.ThrowsAsync<InvalidOperationException>(() => ids.StartAsync(ct));
        Assert.Equal(1, store.Requests);
        Assert.Null(ids.WorkerId);
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
        await ids.StopAsync(ct);
        Assert.Null(store.Released);
    }

    [Fact]
    public async Task CancellationBeforeStartupNeverRequestsAWorker()
    {
        var store = new TestStore();
        using var ids = new RedisIdGenerator(store, Policy(), TimeProvider.System);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ids.StartAsync(stop.Token));
        Assert.Equal(0, store.Requests);
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
    }

    [Fact]
    public async Task UsesServerClockAndStopsBeforeExpiryWithoutWaitingForHeartbeat()
    {
        var store = new TestStore();
        var clock = new ManualClock(Server.AddHours(-12));
        store.OnRequest = () => clock.Advance(750);
        using var ids = new RedisIdGenerator(store, Policy(), clock);
        var ct = TestContext.Current.CancellationToken;
        await ids.StartAsync(ct);
        Assert.Equal(4, ids.WorkerId);
        Assert.Equal((Server, 4, 0), new SnowflakeOptions().Decode(ids.NextId()));
        clock.Advance(9249);
        Assert.Equal(Server.AddMilliseconds(9249), new SnowflakeOptions().Decode(ids.NextId()).Timestamp);
        clock.Advance(1);
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
        Assert.Null(ids.WorkerId);
        clock.Advance(-1);
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
        await ids.StopAsync(ct);
        Assert.NotNull(store.Owner);
        Assert.Equal(store.Owner, store.Released);
    }

    [Fact]
    public async Task LateGrantCannotActivateAnExpiredLease()
    {
        var clock = new ManualClock(Server);
        var store = new TestStore { OnRequest = () => clock.Advance(10000) };
        using var ids = new RedisIdGenerator(store, Policy(), clock);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ids.StartAsync(TestContext.Current.CancellationToken));
        Assert.Null(ids.WorkerId);
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("rollback")]
    [InlineData("exception")]
    [InlineData("late")]
    public async Task FailedRenewalIsTerminal(string mode)
    {
        var clock = new ManualClock(Server);
        var store = new TestStore();
        using var ids = new RedisIdGenerator(store, Policy(fast: true), clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        await ids.StartAsync(token);
        Assert.True(ids.NextId() > 0);
        await store.Renewing.Task.WaitAsync(token);
        if (mode == "exception")
        {
            store.Renewed.SetException(new TimeoutException());
        }
        else
        {
            if (mode == "late")
            {
                clock.Advance(17000);
            }
            store.Renewed.SetResult(mode switch
            {
                "refused" => null,
                "rollback" => Server.ToUnixTimeMilliseconds() - 1,
                _ => Server.ToUnixTimeMilliseconds() + 17000
            });
        }

        while (ids.WorkerId.HasValue)
        {
            await Task.Delay(10, token);
        }
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
        await Assert.ThrowsAsync<InvalidOperationException>(() => ids.StartAsync(token));
        await ids.StopAsync(token);
        Assert.Equal(store.Owner, store.Released);
        Assert.Equal(1, store.Requests);
    }

    [Fact]
    public async Task StopCancelsInFlightRenewalAndLifetimeIsOneShot()
    {
        var store = new TestStore();
        using var ids = new RedisIdGenerator(store, Policy(fast: true), TimeProvider.System);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        await ids.StartAsync(token);
        await store.Renewing.Task.WaitAsync(token);
        await ids.StopAsync(token);
        await ids.StopAsync(token);
        Assert.Equal(store.Owner, store.Released);
        Assert.Equal(1, store.Releases);
        Assert.Throws<InvalidOperationException>(() => ids.NextId());
        await Assert.ThrowsAsync<InvalidOperationException>(() => ids.StartAsync(token));
    }

    private static WorkerPolicy Policy(bool fast = false) => new RedisWorkerOptions
    {
        KeyPrefix = "test",
        FirstWorkerId = 4,
        LastWorkerId = 4,
        RenewInterval = fast ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(5)
    }.Freeze(null);

    private sealed class TestStore : IWorkerLeaseStore
    {
        public long? Grant { get; init; } = Server.ToUnixTimeMilliseconds();
        public string? Owner { get; private set; }
        public string? Released { get; private set; }
        public int Requests { get; private set; }
        public int Releases { get; private set; }
        public Action? OnRequest { get; set; }
        public TaskCompletionSource Renewing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<long?> Renewed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<long?> GrantAsync(int worker, string owner, bool renew, CancellationToken cancellationToken)
        {
            if (renew)
            {
                Renewing.TrySetResult();
                return Renewed.Task.WaitAsync(cancellationToken);
            }

            Requests++;
            Owner = owner;
            OnRequest?.Invoke();
            return Task.FromResult(Grant);
        }

        public Task ReleaseAsync(int worker, string owner, CancellationToken cancellationToken)
        {
            Releases++;
            Released = owner;
            return Task.CompletedTask;
        }
    }
}
