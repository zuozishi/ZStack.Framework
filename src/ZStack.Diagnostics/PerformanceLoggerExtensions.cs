using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace ZStack.Diagnostics;

/// <summary>以固定的非敏感操作名记录开始、结果和耗时，不收集参数、返回值或异常内容。</summary>
public static partial class PerformanceLoggerExtensions
{
    /// <summary>开始手动计时。释放时只记录完成，不推断作用域内是否抛出异常。</summary>
    public static IDisposable CreatePerformanceScope(this ILogger logger, string operation,
        LogLevel logLevel = LogLevel.Information, TimeProvider? timeProvider = null)
        => new Measurement(logger, operation, logLevel, timeProvider);

    /// <summary>同步执行操作并记录其结果。异步操作请使用 MeasureAsync。</summary>
    public static void Measure(this ILogger logger, string operation, Action execute,
        LogLevel logLevel = LogLevel.Information, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        logger.Measure(operation, () =>
        {
            execute();
            return true;
        }, logLevel, timeProvider);
    }

    /// <summary>同步执行操作，原样返回结果或传播异常。异步操作请使用 MeasureAsync。</summary>
    public static T Measure<T>(this ILogger logger, string operation, Func<T> execute,
        LogLevel logLevel = LogLevel.Information, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        using var scope = new Measurement(logger, operation, logLevel, timeProvider);
        try
        {
            var result = execute();
            scope.Result = "ok";
            return result;
        }
        catch (OperationCanceledException error) when (error.CancellationToken.IsCancellationRequested)
        {
            scope.Result = "cancelled";
            throw;
        }
        catch
        {
            scope.Result = "error";
            throw;
        }
    }

    /// <summary>等待异步操作并记录结果。进入前已取消时跳过操作并传播取消。</summary>
    public static Task MeasureAsync(this ILogger logger, string operation, Func<CancellationToken, Task> execute,
        LogLevel logLevel = LogLevel.Information, TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return logger.MeasureAsync(operation, async token =>
        {
            await execute(token).ConfigureAwait(false);
            return true;
        }, logLevel, timeProvider, cancellationToken);
    }

    /// <summary>等待异步操作并原样返回结果或传播异常。进入前已取消时跳过操作并传播取消。</summary>
    public static async Task<T> MeasureAsync<T>(this ILogger logger, string operation,
        Func<CancellationToken, Task<T>> execute, LogLevel logLevel = LogLevel.Information,
        TimeProvider? timeProvider = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(execute);
        using var scope = new Measurement(logger, operation, logLevel, timeProvider);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await execute(cancellationToken).ConfigureAwait(false);
            scope.Result = "ok";
            return result;
        }
        catch (OperationCanceledException error) when (cancellationToken.CanBeCanceled
            ? cancellationToken.IsCancellationRequested
            : error.CancellationToken.IsCancellationRequested)
        {
            scope.Result = "cancelled";
            throw;
        }
        catch
        {
            scope.Result = "error";
            throw;
        }
    }

    [LoggerMessage(EventId = 1, Message = "Started {Operation}")]
    private static partial void Started(ILogger logger, LogLevel level, string operation);

    [LoggerMessage(EventId = 2, Message = "Finished {Operation} with {Result} in {ElapsedMilliseconds} ms")]
    private static partial void Finished(ILogger logger, LogLevel level, string operation, string result,
        double? elapsedMilliseconds);

    private sealed class Measurement : IDisposable
    {
        private readonly ILogger _logger;
        private readonly string _operation;
        private readonly LogLevel _level;
        private readonly Activity? _previous;
        private readonly Activity? _activity;
        private readonly TimeProvider _clock;
        private readonly long? _started;
        private int _disposed;

        internal string Result { get; set; } = "completed";

        internal Measurement(ILogger logger, string operation, LogLevel logLevel, TimeProvider? timeProvider)
        {
            ArgumentNullException.ThrowIfNull(logger);
            ArgumentException.ThrowIfNullOrWhiteSpace(operation);
            if (operation.Length > 128 || operation.Any(c => !char.IsLetterOrDigit(c) && c is not ('.' or '-' or '_')))
            {
                throw new ArgumentException("请使用至多 128 个字母、数字、点、连字符或下划线组成的固定操作名。", nameof(operation));
            }
            if (!Enum.IsDefined(logLevel))
            {
                throw new ArgumentOutOfRangeException(nameof(logLevel));
            }

            _logger = logger;
            _operation = operation;
            _level = logLevel;
            _clock = timeProvider ?? TimeProvider.System;
            _previous = Activity.Current;
            try
            {
                _activity = PerformanceTracker.Source.StartActivity(operation);
            }
            catch (Exception)
            {
                // ActivityStarted 在 Activity.Current 切换后运行，监听器抛错时也要结束已启动的子活动。
                if (Activity.Current is { } current && current != _previous && current.Source == PerformanceTracker.Source)
                {
                    StopActivity(current);
                }
            }
            if (logLevel != LogLevel.None)
            {
                try
                {
                    Started(logger, logLevel, operation);
                }
                catch (Exception)
                {
                    // 日志提供程序故障不能阻止执行或破坏当前追踪上下文。
                }
            }
            try
            {
                _started = _clock.GetTimestamp();
            }
            catch (Exception)
            {
                // 自定义时钟故障时仍执行业务，缺失的耗时不能记为零。
            }
        }

        private double? GetElapsedMilliseconds()
        {
            try
            {
                return _started.HasValue ? _clock.GetElapsedTime(_started.Value).TotalMilliseconds : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void StopActivity(Activity activity)
        {
            try
            {
                activity.Dispose();
            }
            catch (Exception)
            {
                // ActivityStopped 先于运行时恢复父活动被调用，失败后显式恢复当前上下文。
                if (Activity.Current == activity)
                {
                    Activity.Current = _previous;
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }
            try
            {
                var elapsed = GetElapsedMilliseconds();
                _activity?.SetTag("zstack.result", Result);
                _activity?.SetTag("zstack.elapsed_ms", elapsed);
                _activity?.SetStatus(Result switch
                {
                    "ok" => ActivityStatusCode.Ok,
                    "error" => ActivityStatusCode.Error,
                    _ => ActivityStatusCode.Unset
                });
                if (_level != LogLevel.None)
                {
                    Finished(_logger, _level, _operation, Result, elapsed);
                }
            }
            catch (Exception)
            {
                // 不让日志提供程序覆盖业务返回值、原始异常或取消。
            }
            finally
            {
                if (_activity is not null)
                {
                    StopActivity(_activity);
                }
            }
        }
    }
}
