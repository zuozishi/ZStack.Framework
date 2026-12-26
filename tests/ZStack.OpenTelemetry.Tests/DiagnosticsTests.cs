using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Trace;
using ZStack.Diagnostics;

namespace ZStack.OpenTelemetry.Tests;

public sealed class DiagnosticsTests
{
    [Fact]
    public async Task Unsampled_timing_preserves_the_business_result_without_exporting_a_span()
    {
        var token = TestContext.Current.CancellationToken;
        var builder = ConfigurationTests.Builder();
        builder.Configuration["OpenTelemetry:SamplingRatio"] = "0";
        var capture = new TraceCapture();
        builder.Services.AddZStackOpenTelemetry(builder.Configuration)
            .WithTracing(tracing => tracing.AddProcessor(capture));
        using var host = builder.Build();
        await host.StartAsync(token);
        var logger = host.Services.GetRequiredService<ILogger<DiagnosticsTests>>();
        var previous = Activity.Current;
        var result = logger.Measure("reports.unsampled", () => 42);
        Assert.Equal(42, result);
        Assert.Same(previous, Activity.Current);
        await host.StopAsync(token);
        Assert.DoesNotContain(capture.Completed, span => span.Source.Name == PerformanceTracker.ActivitySourceName);
    }

    [Fact]
    public async Task Timing_spans_keep_parent_context_and_omit_arguments_results_and_exceptions()
    {
        var token = TestContext.Current.CancellationToken;
        var builder = ConfigurationTests.Builder();
        var capture = new TraceCapture();
        builder.Services.AddZStackOpenTelemetry(builder.Configuration)
            .WithTracing(tracing => tracing.AddSource("Reports.Tests").AddProcessor(capture));
        using var host = builder.Build();
        await host.StartAsync(token);
        var logger = host.Services.GetRequiredService<ILogger<DiagnosticsTests>>();
        using var source = new ActivitySource("Reports.Tests");
        using var parent = source.StartActivity("request");
        Assert.NotNull(parent);
        var value = await logger.MeasureAsync("reports.read", async ct =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            return "private-data";
        }, cancellationToken: token);
        Assert.Equal("private-data", value);
        Assert.Same(parent, Activity.Current);

        Assert.Throws<InvalidOperationException>(() =>
            logger.Measure("reports.fail", () => throw new InvalidOperationException("private-message")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            logger.MeasureAsync("reports.cancel", _ => Task.CompletedTask,
                cancellationToken: new CancellationToken(true)));
        Assert.Same(parent, Activity.Current);
        await host.StopAsync(token);

        var spans = capture.Completed.Where(a => a.Source.Name == PerformanceTracker.ActivitySourceName).ToArray();
        Assert.Equal(["reports.read", "reports.fail", "reports.cancel"], spans.Select(a => a.OperationName));
        Assert.Equal(["ok", "error", "cancelled"], spans.Select(a => a.GetTagItem("zstack.result") as string));
        Assert.Equal([ActivityStatusCode.Ok, ActivityStatusCode.Error, ActivityStatusCode.Unset],
            spans.Select(a => a.Status));
        Assert.All(spans, span =>
        {
            Assert.Equal(parent.TraceId, span.TraceId);
            Assert.Equal(parent.SpanId, span.ParentSpanId);
            Assert.True(Assert.IsType<double>(span.GetTagItem("zstack.elapsed_ms")) >= 0);
            Assert.Equal(2, span.TagObjects.Count());
            Assert.Null(span.StatusDescription);
            Assert.Empty(span.Events);
            Assert.DoesNotContain("private", string.Join(",", span.TagObjects));
        });
    }
}
