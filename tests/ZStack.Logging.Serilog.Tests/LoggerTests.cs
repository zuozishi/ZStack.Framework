using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Context;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Json;

namespace ZStack.Logging.Serilog.Tests;

public sealed class LoggerTests
{
    [Fact]
    public async Task Host_preserves_structured_fields_scopes_categories_and_activity()
    {
        var original = Log.Logger;
        var sink = new Capture();
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Configuration["Serilog:Properties:Application"] = "Orders";
        builder.Configuration["Serilog:MinimumLevel:Default"] = "Warning";
        builder.Configuration["Serilog:MinimumLevel:Override:Orders"] = "Debug";
        builder.Configuration["Serilog:WriteTo:0:Name"] = "Console";
        builder.Configuration["Serilog:WriteTo:0:Args:restrictedToMinimumLevel"] = "Fatal";
        builder.Services.AddSingleton(sink);
        builder.Services.AddZStackSerilog(builder.Configuration, (sp, output) =>
            output.Sink(sp.GetRequiredService<Capture>()));
        builder.Configuration["Serilog:MinimumLevel:Override:Orders"] = "Error";
        Assert.Empty(sink.Events);
        using (var host = builder.Build())
        {
            Assert.Same(original, Log.Logger);
            var log = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Orders.Import");
            var direct = host.Services.GetRequiredService<global::Serilog.ILogger>();
            direct.Information("filtered by default");
            log.LogTrace("filtered by override");
            using var operation = new Activity("order").SetIdFormat(ActivityIdFormat.W3C).Start();
            using (log.BeginScope(new Dictionary<string, object> { ["Batch"] = 8 }))
            {
                await Task.Yield();
                log.LogDebug("imported {Count}", 24);
            }
            var entry = Assert.Single(sink.Events);
            Assert.Equal(operation.TraceId, entry.TraceId);
            Assert.Equal(operation.SpanId, entry.SpanId);
            Assert.Equal(LogEventLevel.Debug, entry.Level);
            Assert.Equal("imported {Count}", entry.MessageTemplate.Text);
            Assert.Equal(24, Field(entry, "Count"));
            Assert.Equal(8, Field(entry, "Batch"));
            Assert.Equal("Orders", Field(entry, "Application"));
            Assert.Equal("Orders.Import", Field(entry, "SourceContext"));
            Assert.Equal("Import", Field(entry, "ShortSourceContext"));
            direct.ForContext("SourceContext", "Worker").Warning("after scope");
            Assert.False(sink.Events.Last().Properties.ContainsKey("Batch"));
            Assert.Equal("Worker", Field(sink.Events.Last(), "ShortSourceContext"));
            Assert.Equal(0, sink.Disposed);
        }
        Assert.Same(original, Log.Logger);
        Assert.Equal(1, sink.Disposed);
    }

    [Fact]
    public async Task Two_hosts_isolate_sinks_levels_and_scopes_in_the_same_async_flow()
    {
        var first = new Capture();
        var second = new Capture();
        using var left = CreateHost(first, "Error");
        using var right = CreateHost(second, "Information");
        var a = left.Services.GetRequiredService<ILogger<LoggerTests>>();
        var b = right.Services.GetRequiredService<ILogger<LoggerTests>>();
        using (a.BeginScope(new Dictionary<string, object> { ["Tenant"] = "left" }))
        {
            await Task.Yield();
            b.LogInformation("right");
            a.LogInformation("disabled");
            a.LogError("left");
        }

        Assert.Equal("left", Field(Assert.Single(first.Events), "Tenant"));
        Assert.False(Assert.Single(second.Events).Properties.ContainsKey("Tenant"));
        Assert.Equal("right", second.Events.Single().RenderMessage());
    }

    [Fact]
    public void Strict_default_masks_nested_values_and_exception_before_every_sink()
    {
        var sink = new Capture();
        var config = new ConfigurationManager
        {
            ["Serilog:SensitiveProperties:0"] = "Email",
            ["Serilog:Enrich:0"] = "FromLogContext",
            ["Serilog:Properties:ApiKey"] = "sample-private-setting"
        };
        using var log = config.CreateZStackSerilog(output => output.Sink(sink));
        using var context = LogContext.PushProperty("TaskName", "orders");
        var request = new
        {
            Items = new[] { new { Order = 9, Email = "sample-private-mail", Password = "sample-private-password" } },
            Metadata = new Dictionary<string, string>
            {
                ["api-key"] = "sample-private-api-key",
                ["Authorization"] = "sample-private-auth",
                ["name"] = "keep"
            }
        };
        var user = log.ForContext("Cookie", "sample-private-cookie");
        user.Error(new InvalidOperationException("sample-private-stack"),
            "details {@Payload} {ACCESS_TOKEN} {RequestBody} {Link} {Endpoint}", request,
            "sample-private-token", "sample-private-body", "https://host/path?value=sample-private-url",
            new Uri("https://user:sample-private-user@host/"));

        var entry = Assert.Single(sink.Events);
        Assert.Null(entry.Exception);
        Assert.Equal(typeof(InvalidOperationException).FullName, Field(entry, "ExceptionType"));
        Assert.Equal("orders", Field(entry, "TaskName"));
        Assert.Equal("[REDACTED]", Field(entry, "ACCESS_TOKEN"));
        var json = Format(entry);
        Assert.Contains("keep", json);
        Assert.Contains("Order", json);
        Assert.DoesNotContain("sample-private", json);
        Assert.DoesNotContain("sample-private", entry.RenderMessage());
    }

    [Fact]
    public void Unnamed_sensitive_values_and_custom_format_strings_are_not_confused()
    {
        var sink = new Capture();
        using var log = new ConfigurationManager().CreateZStackSerilog(output => output.Sink(sink));
        log.Warning("Authorization: Bearer {Value}", "sample-private");
        log.Warning("password={Value}", "sample-private");
        log.Warning("contact {Password:l}", "sample-private");
        Assert.Equal(3, sink.Events.Count);
        Assert.All(sink.Events, entry => Assert.DoesNotContain("sample-private", Format(entry)));
        Assert.Equal("contact [REDACTED]", sink.Events.Last().RenderMessage());
    }

    [Fact]
    public void Preformatted_scope_is_not_an_unmasked_copy()
    {
        var sink = new Capture();
        using var host = CreateHost(sink, "Information");
        var log = host.Services.GetRequiredService<ILogger<LoggerTests>>();
        using (log.BeginScope("calling {Client} with {AccessToken}", "orders", "sample-private-token"))
        {
            log.LogInformation("request {QueryString}", "?token=sample-private-query");
        }
        var item = Assert.Single(sink.Events);
        Assert.Equal("orders", Field(item, "Client"));
        Assert.DoesNotContain("sample-private", Format(item));
    }

    [Fact]
    public void Standalone_logger_preserves_the_callers_original_event()
    {
        var input = new Capture();
        using var source = new LoggerConfiguration().WriteTo.Sink(input).CreateLogger();
        source.Error(new FormatException("sample-private-error"), "auth {AppSecret}", "sample-private-key");
        var original = Assert.Single(input.Events);
        var output = new Capture();
        using var logger = new ConfigurationManager().CreateZStackSerilog(sinks => sinks.Sink(output));
        logger.Write(original);
        Assert.Equal("sample-private-key", Field(original, "AppSecret"));
        Assert.NotNull(original.Exception);
        Assert.DoesNotContain("sample-private", Format(Assert.Single(output.Events)));
    }

    [Fact]
    public async Task File_output_uses_the_host_content_root_and_is_released_after_shutdown()
    {
        using var directory = new TestDirectory();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = directory.Path });
        builder.Configuration["Serilog:WriteTo:0:Name"] = "File";
        builder.Configuration["Serilog:WriteTo:0:Args:path"] = "logs/orders.jsonl";
        builder.Configuration["Serilog:WriteTo:0:Args:formatter"] = "Json";
        builder.Configuration["Serilog:WriteTo:0:Args:restrictedToMinimumLevel"] = "Warning";
        builder.Services.AddZStackSerilog(builder.Configuration);
        await using (var host = (IAsyncDisposable)builder.Build())
        {
            var app = (IHost)host;
            await app.StartAsync(TestContext.Current.CancellationToken);
            var log = app.Services.GetRequiredService<ILogger<LoggerTests>>();
            log.LogInformation("too low");
            log.LogWarning("order {OrderId} {Password}", 123, "sample-private-password");
            await app.StopAsync(TestContext.Current.CancellationToken);
        }

        var path = Path.Combine(directory.Path, "logs", "orders.jsonl");
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        using var doc = await JsonDocument.ParseAsync(file, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(123, doc.RootElement.GetProperty("Properties").GetProperty("OrderId").GetInt32());
        Assert.DoesNotContain("sample-private", doc.RootElement.GetRawText());
    }

    [Fact]
    public void Independent_loggers_support_explicit_sections_text_and_json_without_a_global_logger()
    {
        using var directory = new TestDirectory();
        var config = new ConfigurationManager();
        var section = config.GetSection("Custom");
        section["MinimumLevel"] = "Debug";
        section["Using:0"] = "Serilog.Sinks.File";
        section["WriteTo:Text:Name"] = "File";
        section["WriteTo:Text:Args:path"] = Path.Combine(directory.Path, "trace.txt");
        section["WriteTo:Text:Args:outputTemplate"] = "{ShortSourceContext} {Message:lj}{NewLine}";
        section["WriteTo:Json:Name"] = "File";
        section["WriteTo:Json:Args:path"] = Path.Combine(directory.Path, "trace.json");
        section["WriteTo:Json:Args:formatter"] = "Serilog.Formatting.Json.JsonFormatter, Serilog";
        using (var log = section.CreateZStackSerilog())
        {
            log.ForContext("SourceContext", "Tasks.Load").Debug("value {Secret}", "sample-private-text");
        }
        Assert.Equal("Load value [REDACTED]", File.ReadAllText(section["WriteTo:Text:Args:path"]!).Trim());
        var json = File.ReadAllText(section["WriteTo:Json:Args:path"]!);
        Assert.DoesNotContain("sample-private", json);
        Assert.Contains("ShortSourceContext", json);
    }

    [Fact]
    public void A_failing_callback_releases_previously_registered_sinks()
    {
        var sink = new Capture();
        Assert.Throws<InvalidOperationException>(() => new ConfigurationManager().CreateZStackSerilog(sinks =>
        {
            sinks.Sink(sink);
            throw new InvalidOperationException("sample failure");
        }));
        Assert.Equal(1, sink.Disposed);
    }

    [Theory]
    [InlineData("Authorization: Bearer sample-private")]
    [InlineData("https://host/orders?code=sample-private")]
    [InlineData("Server=localhost;Password=sample-private")]
    [InlineData("password:sample-private")]
    public void Masks_obvious_unstructured_secrets_in_text_and_values(string text)
    {
        var output = new Capture();
        using var log = new ConfigurationManager().CreateZStackSerilog(sinks => sinks.Sink(output));
        log.Information(text);
        log.Information("input {FreeText}", text);
        Assert.Equal(2, output.Events.Count);
        Assert.All(output.Events, item => Assert.DoesNotContain("sample-private", Format(item)));
    }

    private static IHost CreateHost(Capture sink, string minimum)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Configuration["Serilog:MinimumLevel"] = minimum;
        builder.Services.AddZStackSerilog(builder.Configuration, (_, output) => output.Sink(sink));
        return builder.Build();
    }

    private static string Format(LogEvent entry)
    {
        using var writer = new StringWriter();
        new JsonFormatter(renderMessage: true).Format(entry, writer);
        return writer.ToString();
    }

    private static object? Field(LogEvent entry, string name) =>
        Assert.IsType<ScalarValue>(entry.Properties[name]).Value;

    private sealed class Capture : ILogEventSink, IDisposable
    {
        public ConcurrentQueue<LogEvent> Events { get; } = new();
        public int Disposed { get; private set; }
        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
        public void Dispose() => Disposed++;
    }
}
