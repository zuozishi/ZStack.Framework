using System.Diagnostics;

namespace ZStack.Diagnostics;

/// <summary>通过单调时间戳测量每个作用域的耗时。</summary>
public static class PerformanceTracker
{
    /// <summary>日志计时扩展使用的 ActivitySource 名称，供宿主选择订阅。</summary>
    public const string ActivitySourceName = "ZStack.Diagnostics";

    internal static readonly ActivitySource Source = new(ActivitySourceName);

    /// <summary>开始计时。首次释放时按时钟频率换算耗时，执行一次回调，回调异常向调用方传递。</summary>
    public static IDisposable CreateScope(Action<TimeSpan> notify, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(notify);
        return new CallbackScope(notify, timeProvider ?? TimeProvider.System);
    }

    private sealed class CallbackScope(Action<TimeSpan> notify, TimeProvider clock) : IDisposable
    {
        private readonly long _started = clock.GetTimestamp();
        private Action<TimeSpan>? _notify = notify;

        public void Dispose() => Interlocked.Exchange(ref _notify, null)?.Invoke(clock.GetElapsedTime(_started));
    }
}
