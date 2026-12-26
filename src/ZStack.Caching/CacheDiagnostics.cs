using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ZStack.Caching;

internal static class CacheDiagnostics
{
    private static readonly ActivitySource Source = new("ZStack.Caching");
    private static readonly Meter Meter = new("ZStack.Caching");
    private static readonly Counter<long> Operations = Meter.CreateCounter<long>("zstack.cache.operations", "{operation}");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("zstack.cache.duration", "s");

    public static async Task<T> ObserveAsync<T>(string backend, string operation, CancellationToken token,
        Func<Task<(T Value, string Result)>> execute)
    {
        var start = Stopwatch.GetTimestamp();
        using var activity = Source.StartActivity($"cache.{operation}",
            backend == "redis" ? ActivityKind.Client : ActivityKind.Internal);
        var result = "error";
        try
        {
            token.ThrowIfCancellationRequested();
            var response = await execute();
            result = response.Result;
            return response.Value;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            result = "cancelled";
            throw;
        }
        finally
        {
            // 固定维度，不记录命名空间、键值、异常文本和连接信息。
            var tags = new TagList
            {
                { "cache.backend", backend },
                { "cache.operation", operation },
                { "cache.result", result }
            };
            if (activity is not null)
            {
                foreach (var tag in tags)
                {
                    activity.SetTag(tag.Key, tag.Value);
                }
                activity.SetStatus(result switch
                {
                    "error" => ActivityStatusCode.Error,
                    "cancelled" => ActivityStatusCode.Unset,
                    _ => ActivityStatusCode.Ok
                });
            }
            Duration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds, tags);
            Operations.Add(1, tags);
        }
    }
}
