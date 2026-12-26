using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace ZStack.Diagnostics.Tests;

public sealed class PerformanceLoggerTests
{
    [Fact]
    public void ManualScopeUsesSameLevelAndRecordsOneCompletion()
    {
        using var trace = new TraceCapture();
        var logger = new TestLogger();
        var clock = new ManualClock(8);
        var scope = logger.CreatePerformanceScope("report.build", LogLevel.Debug, clock);
        clock.Advance(1);
        scope.Dispose();
        scope.Dispose();

        Assert.Equal([1, 2], logger.Entries.Select(e => e.Id.Id));
        Assert.All(logger.Entries, entry =>
        {
            Assert.Equal(LogLevel.Debug, entry.Level);
            Assert.Equal("report.build", entry.Fields["Operation"]);
        });
        var completed = logger.Entries[1].Fields;
        Assert.Equal(125d, completed["ElapsedMilliseconds"]);
        Assert.Equal("completed", completed["Result"]);
        var activity = Assert.Single(trace.Stopped);
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        Assert.Equal(125d, activity.GetTagItem("zstack.elapsed_ms"));
    }

    [Fact]
    public async Task NestedAsyncMeasurementsKeepParentAndReturnValues()
    {
        using var trace = new TraceCapture();
        var outerLogger = new TestLogger();
        var innerLogger = new TestLogger();
        var clock = new ManualClock(1000);
        var previous = Activity.Current;
        var result = await outerLogger.MeasureAsync("outer", async token =>
        {
            Assert.Equal(TestContext.Current.CancellationToken, token);
            var outerActivity = Activity.Current;
            Assert.NotNull(outerActivity);
            clock.Advance(1);
            await Task.Yield();
            var computed = innerLogger.Measure("inner", () =>
            {
                clock.Advance(2);
                return 41;
            }, timeProvider: clock);
            Assert.Same(outerActivity, Activity.Current);
            return computed + 1;
        }, timeProvider: clock, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(42, result);
        Assert.Same(previous, Activity.Current);
        Assert.Equal(2d, innerLogger.Entries.Last().Fields["ElapsedMilliseconds"]);
        Assert.Equal(3d, outerLogger.Entries.Last().Fields["ElapsedMilliseconds"]);
        Assert.Equal(["inner", "outer"], trace.Stopped.Select(a => a.OperationName));
        Assert.Same(trace.Stopped[1], trace.Stopped[0].Parent);
        Assert.All(trace.Stopped, activity =>
        {
            Assert.Equal(ActivityKind.Internal, activity.Kind);
            Assert.Equal(ActivityStatusCode.Ok, activity.Status);
            Assert.Equal("ok", activity.GetTagItem("zstack.result"));
        });
    }

    [Fact]
    public async Task PropagatesExceptionsWithoutRecordingThemOrTheReturnValue()
    {
        using var trace = new TraceCapture();
        var logger = new TestLogger();
        const string secret = "private-value";
        var failure = new InvalidOperationException(secret);
        Assert.Equal(secret, logger.Measure("read", () => secret));
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
            logger.Measure("write", () => throw failure)));
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            logger.MeasureAsync("check", async _ =>
            {
                await Task.Yield();
                throw failure;
            }, cancellationToken: TestContext.Current.CancellationToken)));

        Assert.Equal(["ok", "error", "error"],
            logger.Entries.Where(e => e.Id.Id == 2).Select(e => e.Fields["Result"]));
        Assert.All(logger.Entries, entry =>
        {
            Assert.Null(entry.Exception);
            Assert.DoesNotContain(secret, entry.Message);
            Assert.All(entry.Fields.Values, value => Assert.DoesNotContain(secret, value?.ToString() ?? ""));
        });
        Assert.Equal([ActivityStatusCode.Ok, ActivityStatusCode.Error, ActivityStatusCode.Error],
            trace.Stopped.Select(a => a.Status));
        Assert.All(trace.Stopped, activity =>
        {
            Assert.Null(activity.StatusDescription);
            Assert.Empty(activity.Events);
            Assert.All(activity.TagObjects, pair => Assert.DoesNotContain(secret, pair.Value?.ToString() ?? ""));
        });
    }

    [Fact]
    public async Task ObservesCancellationBeforeAndDuringExecution()
    {
        using var trace = new TraceCapture();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var logger = new TestLogger();
        var calls = 0;
        async Task Execute(CancellationToken token)
        {
            calls++;
            await source.CancelAsync();
            token.ThrowIfCancellationRequested();
        }

        for (var index = 0; index < 2; index++)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                logger.MeasureAsync("job", Execute, cancellationToken: source.Token));
            Assert.Equal(source.Token, error.CancellationToken);
        }
        Assert.Equal(1, calls);
        Assert.Throws<OperationCanceledException>(() => logger.Measure("job", source.Token.ThrowIfCancellationRequested));
        Assert.Equal(3, trace.Stopped.Count);
        Assert.All(trace.Stopped, activity =>
        {
            Assert.Equal(ActivityStatusCode.Unset, activity.Status);
            Assert.Equal("cancelled", activity.GetTagItem("zstack.result"));
        });
        Assert.All(logger.Entries.Where(e => e.Id.Id == 2), entry => Assert.Equal("cancelled", entry.Fields["Result"]));
    }

    [Fact]
    public async Task IndependentTimeoutDoesNotCountAsCallerCancellation()
    {
        using var trace = new TraceCapture();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var timeout = new CancellationTokenSource();
        await timeout.CancelAsync();
        var logger = new TestLogger();
        var error = new TaskCanceledException("timeout", null, timeout.Token);
        Assert.Same(error, await Assert.ThrowsAsync<TaskCanceledException>(() =>
            logger.MeasureAsync("query", _ => Task.FromException(error), cancellationToken: caller.Token)));
        Assert.Throws<OperationCanceledException>(() => logger.Measure("query", () =>
            throw new OperationCanceledException()));
        Assert.Equal(["error", "error"], logger.Entries.Where(e => e.Id.Id == 2).Select(e => e.Fields["Result"]));
        Assert.All(trace.Stopped, activity => Assert.Equal(ActivityStatusCode.Error, activity.Status));
    }

    [Fact]
    public void SuppressingLogsKeepsTracingAndExecution()
    {
        using var trace = new TraceCapture();
        var logger = new TestLogger();
        var calls = 0;
        logger.Measure("run", () => { calls++; }, LogLevel.None);
        logger.Enabled = false;
        logger.Measure("run", () => { calls++; });
        Assert.Empty(logger.Entries);
        Assert.Equal(2, calls);
        Assert.Equal(2, trace.Stopped.Count);
    }

    [Fact]
    public void LoggerFailureCannotChangeBusinessOutcome()
    {
        using var trace = new TraceCapture();
        var logger = new TestLogger { ThrowOnWrite = true };
        var failure = new InvalidOperationException();
        var before = Activity.Current;
        Assert.Equal(1, logger.Measure("query", () => 1));
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
            logger.Measure("query", () => throw failure)));
        Assert.Same(before, Activity.Current);
        Assert.Equal(2, trace.Stopped.Count);
    }

    [Theory]
    [InlineData("sample")]
    [InlineData("start")]
    [InlineData("stop")]
    public async Task ListenerFailuresPreserveBusinessResultAndParent(string stage)
    {
        using var parent = new Activity("parent").Start();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == PerformanceTracker.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => stage == "sample"
                ? throw new IOException() : ActivitySamplingResult.AllData,
            ActivityStarted = _ => { if (stage == "start") throw new IOException(); },
            ActivityStopped = _ => { if (stage == "stop") throw new IOException(); }
        };
        ActivitySource.AddActivityListener(listener);
        var logger = new TestLogger();
        var failure = new InvalidOperationException();
        Assert.Equal(42, logger.Measure("read", () => 42));
        Assert.Same(parent, Activity.Current);
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
            logger.Measure("check", () => throw failure)));
        Assert.Same(parent, Activity.Current);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            logger.MeasureAsync("save", _ => Task.FromException(failure),
                cancellationToken: TestContext.Current.CancellationToken)));
        Assert.Same(parent, Activity.Current);
        Assert.Equal(["ok", "error", "error"],
            logger.Entries.Where(e => e.Id.Id == 2).Select(e => e.Fields["Result"]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ClockFailureOmitsDurationWithoutHidingBusinessFailure(int failAt)
    {
        using var trace = new TraceCapture();
        var logger = new TestLogger();
        var failure = new InvalidOperationException();
        var before = Activity.Current;
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
            logger.Measure("read", () => throw failure, timeProvider: new BrokenClock(failAt))));
        Assert.Same(before, Activity.Current);
        var measurement = Assert.Single(trace.Stopped);
        Assert.Null(measurement.GetTagItem("zstack.elapsed_ms"));
        Assert.Equal(ActivityStatusCode.Error, measurement.Status);
        Assert.Null(logger.Entries.Last().Fields["ElapsedMilliseconds"]);
    }

    private sealed class BrokenClock(int failAt) : TimeProvider
    {
        private int _count;
        public override long GetTimestamp() => ++_count == failAt ? throw new IOException() : 0;
    }

    [Fact]
    public void RejectsInvalidArgumentsBeforeStarting()
    {
        var logger = new TestLogger();
        Assert.Throws<ArgumentNullException>(() => ((ILogger)null!).CreatePerformanceScope("read"));
        Assert.Throws<ArgumentNullException>(() => logger.Measure("read", (Action)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => logger.CreatePerformanceScope("read", (LogLevel)99));
        foreach (var name in new[] { "", " ", "user={Id}", "https://example.invalid", "a\nb", new string('z', 129) })
        {
            Assert.Throws<ArgumentException>(() => logger.CreatePerformanceScope(name));
        }
        Assert.Empty(logger.Entries);
    }

    private sealed record Entry(EventId Id, LogLevel Level, string Message,
        Dictionary<string, object?> Fields, Exception? Exception);

    private sealed class TestLogger : ILogger
    {
        public List<Entry> Entries { get; } = [];
        public bool Enabled { get; set; } = true;
        public bool ThrowOnWrite { get; init; }
        public bool IsEnabled(LogLevel logLevel) => Enabled;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (ThrowOnWrite)
            {
                throw new IOException();
            }
            var fields = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(state);
            Entries.Add(new Entry(eventId, logLevel, formatter(state, exception), fields.ToDictionary(), exception));
        }
    }

    private sealed class TraceCapture : IDisposable
    {
        private readonly ActivityListener _listener;
        public List<Activity> Stopped { get; } = [];

        public TraceCapture()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == PerformanceTracker.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = Stopped.Add
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public void Dispose() => _listener.Dispose();
    }
}
