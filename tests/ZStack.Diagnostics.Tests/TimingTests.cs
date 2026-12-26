namespace ZStack.Diagnostics.Tests;

public sealed class TimingTests
{
    [Fact]
    public void ConvertsTimestampFrequencyAndKeepsNestedClocksSeparate()
    {
        var outerClock = new ManualClock(8);
        var innerClock = new ManualClock(1000);
        var observed = new List<TimeSpan>();
        using (PerformanceTracker.CreateScope(observed.Add, outerClock))
        {
            outerClock.Advance(1);
            using (PerformanceTracker.CreateScope(observed.Add, innerClock))
            {
                outerClock.Advance(2);
                innerClock.Advance(7);
            }
        }
        Assert.Equal([TimeSpan.FromMilliseconds(7), TimeSpan.FromMilliseconds(375)], observed);
    }

    [Fact]
    public void ReportsOnceAcrossConcurrentDisposal()
    {
        var count = 0;
        using var scope = PerformanceTracker.CreateScope(_ => Interlocked.Increment(ref count));
        Parallel.For(0, 64, new ParallelOptions { CancellationToken = TestContext.Current.CancellationToken },
            _ => scope.Dispose());
        Assert.Equal(1, count);
    }

    [Fact]
    public void ValidatesCallbackAndDoesNotRetryFailedNotification()
    {
        Assert.Throws<ArgumentNullException>(() => PerformanceTracker.CreateScope(null!));
        var failure = new InvalidOperationException();
        var scope = PerformanceTracker.CreateScope(_ => throw failure);
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(scope.Dispose));
        scope.Dispose();
    }
}

internal sealed class ManualClock(long frequency) : TimeProvider
{
    private long _ticks;
    public void Advance(long ticks) => Interlocked.Add(ref _ticks, ticks);
    public override long TimestampFrequency => frequency;
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);
    public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException("计时不应读取墙上时钟。");
}
