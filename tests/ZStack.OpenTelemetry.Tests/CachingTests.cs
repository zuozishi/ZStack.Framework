using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using ZStack.Caching;

namespace ZStack.OpenTelemetry.Tests;

public sealed class CachingTests
{
    [Fact]
    public async Task BuiltInSubscriptionsOnlyReportBoundedCacheDimensions()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = ConfigurationTests.Builder();
        var capture = new TraceCapture();
        var exporter = new CacheExporter();
        builder.Services.AddZStackMemoryCache(configure: o => o.Prefix = "private-prefix");
        builder.Services.AddZStackOpenTelemetry(builder.Configuration)
            .WithTracing(trace => trace.AddProcessor(capture))
            .WithMetrics(metrics => metrics.AddReader(new BaseExportingMetricReader(exporter)));
        using var host = builder.Build();
        await host.StartAsync(ct);
        var cache = host.Services.GetRequiredService<IZStackCache>();
        const string key = "private-key";
        await cache.GetAsync<string>(key, ct);
        await cache.SetAsync(key, "private-value", cancellationToken: ct);
        await cache.GetAsync<string>(key, ct);
        var keys = await cache.SearchKeysAsync("private-*", cancellationToken: ct);
        Assert.Equal(key, Assert.Single(keys));
        await cache.RemoveAsync(key, ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetOrCreateAsync<int>(key, _ => throw new InvalidOperationException("private-message"), cancellationToken: ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetAsync<int>(key, new CancellationToken(true)));
        Assert.True(host.Services.GetRequiredService<MeterProvider>().ForceFlush(10000));
        await host.StopAsync(ct);

        var spans = capture.Completed.Where(a => a.Source.Name == "ZStack.Caching").ToArray();
        Assert.Equal(["miss", "ok", "hit", "ok", "ok", "error", "cancelled"],
            spans.Select(a => a.GetTagItem("cache.result") as string));
        Assert.Equal("cache.search", spans[3].OperationName);
        Assert.Equal(ActivityStatusCode.Error, spans[5].Status);
        Assert.Equal(ActivityStatusCode.Unset, spans[6].Status);
        Assert.All(spans, span =>
        {
            Assert.Null(span.StatusDescription);
            Assert.Empty(span.Events);
            Assert.Equal("memory", span.GetTagItem("cache.backend"));
            Assert.Equal("cache." + span.GetTagItem("cache.operation"), span.DisplayName);
            Assert.Equal(3, span.TagObjects.Count());
            Assert.DoesNotContain("private", string.Join(",", span.Tags));
        });
        Assert.Contains("cache.operation=search", exporter.Tags);
        Assert.Equal(7, exporter.Counts["zstack.cache.operations"]);
        Assert.Equal(7, exporter.Counts["zstack.cache.duration"]);
        Assert.DoesNotContain("private", string.Join(",", exporter.Tags));
    }

    private sealed class CacheExporter : BaseExporter<Metric>
    {
        public Dictionary<string, long> Counts { get; } = [];
        public HashSet<string> Tags { get; } = [];

        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (var metric in batch)
            {
                if (metric.MeterName != "ZStack.Caching")
                {
                    continue;
                }
                long count = 0;
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    count += metric.Name == "zstack.cache.duration" ? point.GetHistogramCount() : point.GetSumLong();
                    foreach (var tag in point.Tags)
                    {
                        Tags.Add($"{tag.Key}={tag.Value}");
                    }
                }
                Counts[metric.Name] = count;
            }
            return ExportResult.Success;
        }
    }
}
