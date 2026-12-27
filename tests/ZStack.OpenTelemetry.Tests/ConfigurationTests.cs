using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

// ActivitySource、运行时探针和 Meter 由进程广播。不同用例不应并发修改监听范围。
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace ZStack.OpenTelemetry.Tests;

internal sealed class TraceCapture : BaseProcessor<Activity>
{
    public ConcurrentQueue<Activity> Completed { get; } = new();
    public override void OnEnd(Activity data) => Completed.Enqueue(data);
}

public sealed class ConfigurationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Prefix = "OpenTelemetry:";

    internal static HostApplicationBuilder Builder() =>
        Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });

    [Theory]
    [InlineData("OpenTelemetry", "invalid")]
    [InlineData(Prefix + "Unknown", "unused")]
    [InlineData(Prefix + "ServiceName", "   ")]
    [InlineData(Prefix + "ServiceNameSpace", "invalid\nname")]
    [InlineData(Prefix + "ServiceVersion", " 1")]
    [InlineData(Prefix + "Metrics", "name")]
    [InlineData(Prefix + "Traces:a", "name")]
    [InlineData(Prefix + "Traces:1", "name")]
    [InlineData(Prefix + "Metrics:0", " ")]
    [InlineData(Prefix + "Traces:0", "*")]
    [InlineData(Prefix + "SamplingRatio", "NaN")]
    [InlineData(Prefix + "SamplingRatio", "1.01")]
    [InlineData(Prefix + "SamplingRatio", "-0.01")]
    [InlineData(Prefix + "SamplingRatio", "secret-sample")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "file:///tmp/trace")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "http://user:secret-token@localhost/")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "https://localhost/?token=secret-token")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "https://localhost/#secret-token")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "https://localhost:0")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "http://localhost/unsupported/grpc/path")]
    [InlineData("OTEL_EXPORTER_OTLP_PROTOCOL", "invalid-protocol")]
    public void Invalid_configuration_is_rejected_before_registration(string key, string value)
    {
        var builder = Builder();
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:4317";
        builder.Configuration[key] = value;
        var before = builder.Services.Count;
        var exception = Assert.Throws<OptionsValidationException>(() =>
            builder.Services.AddZStackOpenTelemetry(builder.Configuration));
        Assert.DoesNotContain("secret-", exception.ToString());
        Assert.Equal(before, builder.Services.Count);
    }

    [Fact]
    public void Duplicate_names_and_registrations_are_rejected()
    {
        var builder = Builder();
        builder.Configuration[Prefix + "Metrics:0"] = "Example";
        builder.Configuration[Prefix + "Metrics:1"] = "example";
        Assert.Throws<OptionsValidationException>(() => builder.Services.AddZStackOpenTelemetry(builder.Configuration));
        builder.Configuration[Prefix + "Metrics:1"] = "Example.Second";
        Assert.Throws<ArgumentException>(() => builder.Services.AddZStackOpenTelemetry(builder.Configuration.GetSection("OpenTelemetry")));
        builder.Services.AddZStackOpenTelemetry(builder.Configuration);
        Assert.Throws<InvalidOperationException>(() => builder.Services.AddZStackOpenTelemetry(builder.Configuration));
    }

    [Fact]
    public async Task Hosts_keep_separate_resources_sources_and_lifetimes()
    {
        static IHost Create(string name, string source, TraceCapture capture)
        {
            var builder = Builder();
            builder.Configuration[Prefix + "Traces:0"] = source;
            builder.Configuration[Prefix + "ServiceName"] = name;
            builder.Configuration[Prefix + "ServiceVersion"] = "2.1";
            builder.Configuration[Prefix + "ServiceNameSpace"] = "suite";
            builder.Services.AddZStackOpenTelemetry(builder.Configuration).WithTracing(t => t.AddProcessor(capture));
            builder.Configuration[Prefix + "ServiceName"] = "changed";
            return builder.Build();
        }

        using var first = new ActivitySource("Tests.First");
        using var second = new ActivitySource("Tests.Second");
        using var ignored = new ActivitySource("Tests.Unsubscribed");
        var captureA = new TraceCapture();
        var captureB = new TraceCapture();
        using var b = Create("second", second.Name, captureB);
        await b.StartAsync(Token);
        using (var a = Create("first", first.Name, captureA))
        {
            await a.StartAsync(Token);
            Assert.Null(ignored.StartActivity());
            first.StartActivity("A")!.Dispose();
            second.StartActivity("B")!.Dispose();
            Assert.Equal("A", Assert.Single(captureA.Completed).DisplayName);
            Assert.Equal("B", Assert.Single(captureB.Completed).DisplayName);

            var resource = a.Services.GetRequiredService<TracerProvider>().GetResource().Attributes.ToDictionary();
            var metrics = a.Services.GetRequiredService<MeterProvider>().GetResource().Attributes.ToDictionary();
            Assert.Equal("first", resource["service.name"]);
            Assert.Equal("2.1", resource["service.version"]);
            Assert.Equal("suite", resource["service.namespace"]);
            Assert.Equal(resource["service.instance.id"], metrics["service.instance.id"]);
            var other = b.Services.GetRequiredService<TracerProvider>().GetResource().Attributes.ToDictionary();
            Assert.Equal("second", other["service.name"]);
            Assert.NotEqual(resource["service.instance.id"], other["service.instance.id"]);
            await a.StopAsync(Token);
        }

        Assert.False(first.HasListeners());
        second.StartActivity("C")!.Dispose();
        Assert.Equal(2, captureB.Completed.Count);
        await b.StopAsync(Token);
    }

    [Fact]
    public async Task No_endpoint_registers_no_network_exporter_and_uses_the_host_name()
    {
        var builder = Builder();
        builder.Environment.ApplicationName = "host-fallback";
        builder.Services.AddZStackOpenTelemetry(builder.Configuration);
        using var host = builder.Build();
        await host.StartAsync(Token);
        var traces = host.Services.GetRequiredService<TracerProvider>();
        var metrics = host.Services.GetRequiredService<MeterProvider>();
        Assert.Equal("host-fallback", traces.GetResource().Attributes.ToDictionary()["service.name"]);
        Assert.Equal("host-fallback", metrics.GetResource().Attributes.ToDictionary()["service.name"]);
        Assert.DoesNotContain(builder.Services, d => d.ServiceType.Assembly.GetName().Name ==
            "OpenTelemetry.Exporter.OpenTelemetryProtocol");
        await host.StopAsync(Token);
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("1", true)]
    public async Task Sampling_respects_recorded_and_unsampled_remote_parents(string ratio, bool recorded)
    {
        var builder = Builder();
        builder.Configuration[Prefix + "Traces:0"] = "Tests.Sampling";
        builder.Configuration[Prefix + "SamplingRatio"] = ratio;
        var capture = new TraceCapture();
        builder.Services.AddZStackOpenTelemetry(builder.Configuration).WithTracing(t => t.AddProcessor(capture));
        using var host = builder.Build();
        await host.StartAsync(Token);
        using var source = new ActivitySource("Tests.Sampling");
        using (var root = source.StartActivity("root"))
        {
            Assert.Equal(recorded, root?.Recorded == true);
        }
        foreach (var flags in new[] { ActivityTraceFlags.Recorded, ActivityTraceFlags.None })
        {
            var remote = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), flags, isRemote: true);
            using var child = source.StartActivity("child", ActivityKind.Server, remote);
            Assert.Equal(flags == ActivityTraceFlags.Recorded, child?.Recorded == true);
        }
        Assert.Equal(recorded ? 2 : 1, capture.Completed.Count);
        await host.StopAsync(Token);
    }
}
