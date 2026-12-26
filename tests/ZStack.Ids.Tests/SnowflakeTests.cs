using Microsoft.Extensions.DependencyInjection;
using ZStack.Ids.Redis;

namespace ZStack.Ids.Tests;

public sealed class SnowflakeTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, 12)]
    [InlineData(23, 2)]
    [InlineData(10, 0)]
    [InlineData(1, 23)]
    [InlineData(20, 12)]
    public void RejectsInvalidLayout(int workerBits, int sequenceBits)
    {
        var options = new SnowflakeOptions { WorkerIdBits = workerBits, SequenceBits = sequenceBits };
        Assert.Throws<ArgumentOutOfRangeException>(() => new SnowflakeIdGenerator(0, options));
    }

    [Fact]
    public void RejectsInvalidEpochTimeoutAndWorker()
    {
        Assert.Throws<ArgumentException>(() => new SnowflakeOptions { Epoch = Epoch.AddTicks(1) }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SnowflakeOptions { SequenceWaitTimeout = TimeSpan.FromMilliseconds(-1) }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddZStackIds(1024));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SnowflakeIdGenerator(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SnowflakeOptions().Decode(0));
    }

    [Fact]
    public void LayoutRoundTripsAndNeverReturnsTheZeroSentinel()
    {
        var options = new SnowflakeOptions { Epoch = Epoch, WorkerIdBits = 8, SequenceBits = 10 };
        var clock = new ManualClock(Epoch);
        var zero = new SnowflakeIdGenerator(0, options, clock);
        Assert.Equal(1, zero.NextId());
        var remote = new SnowflakeIdGenerator(255, options, clock);
        Assert.Equal((Epoch, 255, 0), options.Decode(remote.NextId()));
        Assert.Equal((Epoch, 255, 1), options.Decode(remote.NextId()));
        clock.Advance(16);
        Assert.Equal((Epoch.AddMilliseconds(16), 255, 0), options.Decode(remote.NextId()));
    }

    [Fact]
    public void NeverWrapsTheTimestampOrUsesASignBit()
    {
        var clock = new ManualClock(Epoch.AddMilliseconds(-1));
        var options = new SnowflakeOptions { Epoch = Epoch, WorkerIdBits = 10, SequenceBits = 21 };
        var generator = new SnowflakeIdGenerator(1023, options, clock);
        Assert.Throws<InvalidOperationException>(() => generator.NextId());
        clock.Advance(1L << 32);
        var last = options.Decode(generator.NextId());
        Assert.Equal(Epoch.AddMilliseconds(uint.MaxValue), last.Timestamp);
        Assert.Equal(1023, last.WorkerId);
        clock.Advance(1);
        Assert.Throws<InvalidOperationException>(() => generator.NextId());
    }

    [Fact]
    public void RollbackCannotResetSequence()
    {
        var clock = new ManualClock(Epoch);
        var generator = new SnowflakeIdGenerator(5, timeProvider: clock);
        var first = generator.NextId();
        clock.Advance(-2);
        Assert.Throws<InvalidOperationException>(() => generator.NextId());
        clock.Advance(2);
        Assert.Equal(first + 1, generator.NextId());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void SequenceExhaustionDoesNotBorrowFutureTime(int milliseconds)
    {
        var options = new SnowflakeOptions { SequenceBits = 1, SequenceWaitTimeout = TimeSpan.FromMilliseconds(milliseconds) };
        var clock = new ManualClock(Epoch);
        var generator = new SnowflakeIdGenerator(1, options, clock);
        var first = generator.NextId();
        Assert.Equal(first + 1, generator.NextId());
        Assert.Throws<InvalidOperationException>(() => generator.NextId());
        clock.Advance(1);
        Assert.Equal((Epoch.AddMilliseconds(1), 1, 0), options.Decode(generator.NextId()));
    }

    [Fact]
    public void ConcurrentRequestsShareOneSequence()
    {
        var clock = new ManualClock(Epoch);
        var generator = new SnowflakeIdGenerator(2, timeProvider: clock);
        var result = new long[4096];
        Parallel.For(0, result.Length, new ParallelOptions
        {
            CancellationToken = TestContext.Current.CancellationToken
        }, i => result[i] = generator.NextId());
        Array.Sort(result);
        var start = result[0];
        Assert.Equal(Enumerable.Range(0, result.Length).Select(n => start + n), result);
    }

    [Fact]
    public void ContainersAndScopesDoNotShareGlobalConfiguration()
    {
        using var first = new ServiceCollection().AddSingleton<TimeProvider>(new ManualClock(Epoch))
            .AddZStackIds(1).BuildServiceProvider();
        using var second = new ServiceCollection().AddSingleton<TimeProvider>(new ManualClock(Epoch))
            .AddZStackIds(2).BuildServiceProvider();
        using var scope = first.CreateScope();
        var options = new SnowflakeOptions();
        var local = first.GetRequiredService<IIdGenerator>();
        Assert.Same(local, scope.ServiceProvider.GetRequiredService<IIdGenerator>());
        Assert.Equal((Epoch, 1, 0), options.Decode(local.NextId()));
        Assert.Equal((Epoch, 2, 0), options.Decode(second.GetRequiredService<IIdGenerator>().NextId()));
        Assert.Equal((Epoch, 1, 1), options.Decode(local.NextId()));
    }

    [Fact]
    public void RejectsMultipleDefaultGeneratorsInEitherOrder()
    {
        var fixedIds = new ServiceCollection().AddZStackIds(1);
        Assert.Throws<InvalidOperationException>(() => fixedIds.AddZStackIds(1));
        Assert.Throws<InvalidOperationException>(() => fixedIds.AddZStackRedisIds(o => o.KeyPrefix = "a"));
        var redis = new ServiceCollection().AddZStackRedisIds(o => o.KeyPrefix = "a");
        Assert.Throws<InvalidOperationException>(() => redis.AddZStackIds(1));
        Assert.Throws<InvalidOperationException>(() => redis.AddZStackRedisIds(o => o.KeyPrefix = "a"));
    }
}

internal sealed class ManualClock(DateTimeOffset initial) : TimeProvider
{
    private long _now;
    public void Advance(long milliseconds) => Interlocked.Add(ref _now, milliseconds);
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => Interlocked.Read(ref _now);
    public override DateTimeOffset GetUtcNow() => initial.AddMilliseconds(GetTimestamp());
}
