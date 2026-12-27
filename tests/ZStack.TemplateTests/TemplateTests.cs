using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using static ZStack.TemplateTests.TemplatePackages;

namespace ZStack.TemplateTests;

public sealed partial class TemplateTests(TemplatePackages packages) : IClassFixture<TemplatePackages>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task RunGeneratedTestsAsync(string directory, string name, params string[] requiredTests)
    {
        var reports = Environment.GetEnvironmentVariable("ZSTACK_TEMPLATE_RESULTS") ?? directory;
        var report = $"Generated.{name}.{Framework}.trx";
        await packages.Dotnet.RunAsync(directory, "test", "-c", "Release", "--no-restore",
            "--results-directory", reports, "--logger", $"trx;LogFileName={report}");
        var results = XDocument.Load(Path.Combine(reports, report));
        var counters = results.Descendants().Single(element => element.Name.LocalName == "Counters");
        var passed = (int)counters.Attribute("passed")!;
        Assert.True(passed > 0);
        Assert.Equal((int)counters.Attribute("total")!, passed);
        var executed = results.Descendants().Where(item => item.Name.LocalName == "UnitTestResult")
            .Select(item => ((string)item.Attribute("testName")!).Split('(')[0].Split('.').Last()).ToHashSet();
        Assert.Contains("HealthAndOrderAreAvailable", executed);
        foreach (var required in requiredTests)
            Assert.Contains(required, executed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishedWebApiExposesOnlySelectedDocumentationInDevelopment(bool scalar)
    {
        var name = scalar ? "Docs.Interactive" : "Docs.Json";
        var directory = await packages.GenerateAsync("zstack-webapi", name, scalar, scalar ? "--scalar" : "--openapi");
        List<string> expected = ["ZStack.AspNetCore", "ZStack.AspNetCore.OpenApi"];
        if (scalar)
        {
            expected.AddRange(["ZStack.Configuration", "ZStack.AspNetCore.Scalar"]);
        }
        packages.CheckReferences(Path.Combine(directory, "src"), [.. expected]);
        await RunGeneratedTestsAsync(directory, name, "DevelopmentDocumentsTheOrderEndpoint");

        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "src", "-c", "Release", "--no-restore", "-o", output);
        Assert.Equal(scalar, File.Exists(Path.Combine(output, "Scalar.AspNetCore.dll")));
        var app = Path.Combine(output, $"{name}.dll");
        await packages.Dotnet.WithServerAsync(app, async client =>
        {
            foreach (var path in new[] { "/openapi/default.json", "/scalar/" })
            {
                using var response = await client.GetAsync(path, Token);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        });
        await packages.Dotnet.WithServerAsync(app, async client =>
        {
            var doc = await client.GetFromJsonAsync<JsonElement>("/openapi/default.json", Token);
            Assert.Equal("Orders", doc.GetProperty("info").GetProperty("title").GetString());
            var paths = doc.GetProperty("paths");
            Assert.True(paths.TryGetProperty("/api/health", out _));
            var order = paths.GetProperty("/api/orders/{id}").GetProperty("get");
            Assert.Equal("按编号查询订单", order.GetProperty("summary").GetString());
            var responses = order.GetProperty("responses");
            Assert.True(responses.GetProperty("200").GetProperty("content")
                .GetProperty("application/json").TryGetProperty("schema", out _));
            foreach (var status in new[] { "400", "404" })
            {
                Assert.True(responses.GetProperty(status).GetProperty("content")
                    .GetProperty("application/problem+json").TryGetProperty("schema", out _));
            }
            using var page = await client.GetAsync("/scalar/", Token);
            Assert.Equal(scalar ? HttpStatusCode.OK : HttpStatusCode.NotFound, page.StatusCode);
            if (scalar)
            {
                Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
            }
        }, "--environment=Development", "--OpenApi:Groups:default=Orders");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SerilogConsoleWritesOneStructuredEventPerOperation(bool background)
    {
        var name = background ? "Logging.Worker" : "Logging.Import";
        var directory = await packages.GenerateAsync("zstack-console", name, false,
            background ? ["--serilog", "--hangfire-serilog"] : ["--serilog"]);
        if (background)
        {
            packages.CheckJobReferences(directory, "memory", true, false, "ZStack.Configuration");
        }
        else
        {
            packages.CheckReferences(directory, "ZStack.Configuration", "ZStack.Logging.Serilog");
        }
        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "-c", "Release", "--no-restore", "-o", output);
        var app = Path.Combine(output, name + ".dll");
        var result = await packages.Dotnet.RunAsync(Path.GetDirectoryName(directory)!, app, "--Jobs:RunOnce=true",
            "--Serilog:WriteTo:0:Name=Console", "--Serilog:WriteTo:0:Args:formatter=Json",
            "--Serilog:Properties:Application=Import", "--Serilog:MinimumLevel:Override:Microsoft=Warning");
        var records = result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToArray();
        var info = Assert.Single(records, e => e.GetProperty("MessageTemplate").GetString() ==
            (background ? "Heartbeat {JobId} Succeeded" : "每批处理 {BatchSize} 条记录"));
        var fields = info.GetProperty("Properties");
        Assert.Equal("Import", fields.GetProperty("Application").GetString());
        Assert.Equal("Program", fields.GetProperty("ShortSourceContext").GetString());
        if (!background)
        {
            Assert.Equal(100, fields.GetProperty("BatchSize").GetInt32());
            Assert.DoesNotContain("Microsoft.AspNetCore.App",
                await File.ReadAllTextAsync(Path.Combine(output, name + ".runtimeconfig.json"), Token));
        }
    }

    [Fact]
    public async Task SerilogWebCorrelatesTheHttpTraceAndProtectsTheQueryInTheFile()
    {
        const string name = "Logging.Api";
        var directory = await packages.GenerateAsync("zstack-webapi", name, false, "--serilog", "--opentelemetry");
        packages.CheckReferences(Path.Combine(directory, "src"), "ZStack.AspNetCore", "ZStack.Logging.Serilog",
            "ZStack.OpenTelemetry", "ZStack.OpenTelemetry.AspNetCore");
        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "src", "-c", "Release", "--no-restore", "-o", output);
        const string trace = "ce8d7914cdb84e8698910d403010b427";
        await packages.Dotnet.WithServerAsync(Path.Combine(output, name + ".dll"), async client =>
        {
            client.DefaultRequestHeaders.Add("traceparent", $"00-{trace}-1234567890abcdef-01");
            var result = await client.GetFromJsonAsync<JsonElement>("/api/examples/telemetry?token=sample-private", Token);
            Assert.Equal(trace, result.GetProperty("traceId").GetString());
        }, "--Serilog:WriteTo:0:Name=Console", "--Serilog:WriteTo:1:Name=File",
            "--Serilog:WriteTo:1:Args:path=logs/web.jsonl", "--Serilog:WriteTo:1:Args:formatter=Json");
        using var stream = File.Open(Path.Combine(output, "logs", "web.jsonl"), FileMode.Open,
            FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var log = await reader.ReadToEndAsync(Token);
        Assert.DoesNotContain("sample-private", log);
        Assert.Contains(trace, log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TelemetryConsoleUsesAnIndependentRuntime(bool qingTui)
    {
        var name = qingTui ? "Messaging.Trace" : "Import.Trace";
        var directory = await packages.GenerateAsync("zstack-console", name, false,
            qingTui ? ["--opentelemetry", "--qingtui"] : ["--opentelemetry"]);
        List<string> libraries = ["ZStack.Configuration", "ZStack.OpenTelemetry"];
        List<string> args = ["--Logging:Console:FormatterName=json"];
        if (qingTui)
        {
            libraries.Add("ZStack.Caching");
            libraries.Add("ZStack.QingTui");
            args.AddRange(["--QingTuiClient:Clients:0:AppId=offline", "--QingTuiClient:Clients:0:Secret=test-only"]);
        }
        packages.CheckReferences(directory, [.. libraries]);
        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "-c", "Release", "--no-restore", "-o", output);
        var app = Path.Combine(output, name + ".dll");
        var log = await packages.Dotnet.RunAsync(directory, [app, .. args]);
        Assert.Equal(100, ReadBatchSize(log));
        Assert.DoesNotContain("test-only", log);
        Assert.DoesNotContain("Microsoft.AspNetCore.App",
            await File.ReadAllTextAsync(Path.Combine(output, name + ".runtimeconfig.json"), Token));
    }

    [Fact]
    public async Task WebApiCombinesQingTuiAndTelemetryWithoutACollector()
    {
        const string name = "Messaging.TraceApi";
        var directory = await packages.GenerateAsync("zstack-webapi", name, false, "--qingtui", "--opentelemetry");
        packages.CheckReferences(Path.Combine(directory, "src"), "ZStack.AspNetCore", "ZStack.Caching", "ZStack.QingTui",
            "ZStack.OpenTelemetry", "ZStack.OpenTelemetry.AspNetCore");
        await RunGeneratedTestsAsync(directory, name, "QingTuiClientResolvesOffline");
    }

    [Fact]
    public async Task TelemetryWebTracksAnIncomingTraceWithHangfireEnabled()
    {
        const string name = "Orders.Trace";
        var directory = await packages.GenerateAsync("zstack-webapi", name, false, "--opentelemetry", "--hangfire");
        packages.CheckJobReferences(Path.Combine(directory, "src"), "memory", false, false,
            "ZStack.AspNetCore", "ZStack.OpenTelemetry", "ZStack.OpenTelemetry.AspNetCore");
        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "src", "-c", "Release", "--no-restore", "-o", output);
        await packages.Dotnet.WithServerAsync(Path.Combine(output, name + ".dll"), async client =>
        {
            const string trace = "1234567890abcdef1234567890abcdef";
            client.DefaultRequestHeaders.Add("traceparent", $"00-{trace}-1234567890abcdef-01");
            var result = await client.GetFromJsonAsync<JsonElement>("/api/examples/telemetry", Token);
            Assert.Equal(trace, result.GetProperty("traceId").GetString());
        });
    }

    [Fact]
    public async Task ConsoleLoadsDefaultsAndRejectsInvalidInputAfterPublish()
    {
        const string name = "Import.Job";
        var directory = await packages.GenerateAsync("zstack-console", name);
        packages.CheckReferences(directory, "ZStack.Configuration");
        Assert.False(File.Exists(Path.Combine(directory, "BackgroundJobs.cs")));
        Assert.False(File.Exists(Path.Combine(directory, "appsettings.json")));
        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "-c", "Release", "--no-restore", "-o", output);
        var built = Path.Combine(directory, "bin", "Release", Framework, $"{name}.dll");
        var published = Path.Combine(output, $"{name}.dll");
        const string jsonLog = "--Logging:Console:FormatterName=json";
        var outside = Path.GetDirectoryName(directory)!;
        var defaults = await packages.Dotnet.RunAsync(directory, built, jsonLog);
        Assert.Equal(100, ReadBatchSize(defaults));
        Assert.True(File.Exists(Path.Combine(output, "Configuration", "defaults", "import.json")));
        var publishedDefaults = await packages.Dotnet.RunAsync(outside, published, jsonLog);
        Assert.Equal(100, ReadBatchSize(publishedDefaults));
        var custom = await packages.Dotnet.RunAsync(outside, published, jsonLog, "--Import:BatchSize=250");
        Assert.Equal(250, ReadBatchSize(custom));
        await packages.Dotnet.RunAsync(outside, 1, published, "--Import:BatchSize=0");
        var runtime = await File.ReadAllTextAsync(Path.Combine(output, $"{name}.runtimeconfig.json"), Token);
        Assert.DoesNotContain("Microsoft.AspNetCore.App", runtime);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConsoleWithQingTuiRunsOffline(bool hangfire)
    {
        var name = hangfire ? "Messaging.Worker" : "Messaging.Job";
        var directory = await packages.GenerateAsync("zstack-console", name, false,
            hangfire ? ["--qingtui", "--hangfire"] : ["--qingtui"]);
        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "-c", "Release", "--no-restore", "-o", output);
        var assembly = Path.Combine(output, name + ".dll");
        if (hangfire)
        {
            packages.CheckJobReferences(directory, "memory", false, false, "ZStack.Configuration", "ZStack.Caching", "ZStack.QingTui");
            var run = await packages.Dotnet.RunAsync(directory, assembly, "--Jobs:RunOnce=true");
            Assert.Contains("Succeeded", run);
        }
        else
        {
            packages.CheckReferences(directory, "ZStack.Configuration", "ZStack.Caching", "ZStack.QingTui");
            const string jsonLog = "--Logging:Console:FormatterName=json";
            var offline = await packages.Dotnet.RunAsync(directory, assembly, jsonLog);
            Assert.Equal(100, ReadBatchSize(offline));
            var configured = await packages.Dotnet.RunAsync(directory, assembly, jsonLog,
                "--QingTuiClient:Clients:0:AppId=offline-test", "--QingTuiClient:Clients:0:Secret=test-only");
            Assert.Equal(100, ReadBatchSize(configured));
            Assert.DoesNotContain("test-only", configured);
        }
    }

    [Theory]
    [InlineData("memory", false)]
    [InlineData("Redis", true)]
    [InlineData("PostgreSql", false)]
    [InlineData("SqlServer", true)]
    public async Task ConsoleWorkerUsesOnlyItsSelectedStorage(string storage, bool serilog)
    {
        var name = "Worker." + storage;
        var directory = await packages.GenerateAsync("zstack-console", name, false, JobOptions(storage, serilog));
        packages.CheckJobReferences(directory, storage, serilog, false, "ZStack.Configuration");
        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "-c", "Release", "--no-restore", "-o", output);
        Assert.True(File.Exists(Path.Combine(output, "appsettings.json")));
        if (storage == "memory")
        {
            var run = await packages.Dotnet.RunAsync(directory, Path.Combine(output, name + ".dll"), "--Jobs:RunOnce=true");
            Assert.Contains("Succeeded", run);
        }
    }

    [Theory]
    [InlineData("memory", true, true)]
    [InlineData("Redis", false, false)]
    [InlineData("PostgreSql", true, true)]
    [InlineData("SqlServer", false, true)]
    public async Task WebWorkerTestsUseIsolatedMemoryEvenForPersistentStorage(string storage, bool serilog, bool dashboard)
    {
        var name = "Jobs." + storage;
        var directory = await packages.GenerateAsync("zstack-webapi", name, dashboard, JobOptions(storage, serilog, dashboard));
        var source = Path.Combine(directory, "src");
        packages.CheckJobReferences(source, storage, serilog, dashboard,
            dashboard ? ["ZStack.AspNetCore", "ZStack.Configuration"] : ["ZStack.AspNetCore"]);
        await RunGeneratedTestsAsync(directory, name, dashboard
            ? ["HeartbeatRunsInIsolatedStorage", "OnlyJobReadersSeeRecurringJobs"]
            : ["HeartbeatRunsInIsolatedStorage"]);
        if (storage == "memory")
        {
            var output = Path.Combine(directory, "published");
            await packages.Dotnet.RunAsync(directory, "publish", "src", "-c", "Release", "--no-restore", "-o", output);
            await packages.Dotnet.WithServerAsync(Path.Combine(output, name + ".dll"), async client =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/hangfire/recurring");
                request.Headers.Add("X-Test-Role", "JobReader");
                using var response = await client.SendAsync(request, Token);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            });
        }
    }

    [Theory]
    [InlineData("memory", false, false)]
    [InlineData("redis", false, false)]
    [InlineData("memory", true, false)]
    [InlineData("redis", true, false)]
    [InlineData("memory", false, true)]
    [InlineData("redis", false, true)]
    [InlineData("memory", true, true)]
    [InlineData("redis", true, true)]
    public async Task CacheIsOptInAndUsesSelectedBackend(string backend, bool web, bool qingTui)
    {
        var name = (web ? "Orders." : "Import.") + backend + (qingTui ? ".Messaging" : "");
        List<string> switches = ["--cache", backend, "--opentelemetry"];
        if (qingTui)
            switches.Add("--qingtui");
        var directory = await packages.GenerateAsync(web ? "zstack-webapi" : "zstack-console",
            name, false, [.. switches]);
        List<string> expected = [web ? "ZStack.AspNetCore" : "ZStack.Configuration", "ZStack.Caching", "ZStack.OpenTelemetry"];
        if (qingTui)
            expected.Add("ZStack.QingTui");
        if (web)
        {
            expected.Add("ZStack.OpenTelemetry.AspNetCore");
        }
        if (backend == "redis")
        {
            expected.Add("ZStack.Caching.Redis");
            if (qingTui)
                expected.Add("ZStack.QingTui.Redis");
        }
        var source = web ? Path.Combine(directory, "src") : directory;
        packages.CheckReferences(source, [.. expected]);
        if (web)
            await RunGeneratedTestsAsync(directory, name, "CacheReusesGeneratedValue", "TelemetryEndpointIsAvailable");
        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", web ? "src" : ".", "-c", "Release", "--no-restore", "-o", output);
        var app = Path.Combine(output, name + ".dll");
        List<string> options = [];
        if (qingTui)
        {
            options.AddRange(["--QingTuiClient:Clients:0:AppId=offline", "--QingTuiClient:Clients:0:Secret=test-only"]);
            if (backend == "redis")
                options.Add("--QingTuiCache:Key=" + Convert.ToBase64String(new byte[32]));
        }
        if (backend == "redis")
        {
            var input = Environment.GetEnvironmentVariable("ZSTACK_TEST_CACHE_REDIS_PORT");
            if (string.IsNullOrWhiteSpace(input))
            {
                return;
            }
            Assert.True(int.TryParse(input, out var port) && port is > 0 and <= 65535);
            options.Add($"--ConnectionStrings:Cache=127.0.0.1:{port},defaultDatabase=11");
            options.Add($"--Cache:Prefix=template-{Guid.NewGuid():N}");
        }
        if (!web)
        {
            var log = await packages.Dotnet.RunAsync(directory, [app, "--Logging:Console:FormatterName=json", .. options]);
            Assert.Contains("GeneratedAt", log);
            Assert.Equal(100, ReadBatchSize(log));
            return;
        }
        await packages.Dotnet.WithServerAsync(app, async client =>
        {
            const string route = "/api/examples/cache";
            var first = await client.GetFromJsonAsync<JsonElement>(route, Token);
            var next = await client.GetFromJsonAsync<JsonElement>(route, Token);
            Assert.Equal(first.GetProperty("generatedAt").GetDateTimeOffset(), next.GetProperty("generatedAt").GetDateTimeOffset());
        }, [.. options]);
    }

    private static string[] JobOptions(string storage, bool serilog, bool dashboard = false)
    {
        List<string> args = [];
        if (storage == "memory" && !serilog)
        {
            args.Add("--hangfire");
        }
        if (storage != "memory")
        {
            args.AddRange(["--hangfire-storage", storage.ToLowerInvariant()]);
        }
        if (serilog)
        {
            args.Add("--hangfire-serilog");
        }
        if (dashboard)
        {
            args.Add("--hangfire-dashboard");
        }
        return [.. args];
    }

    private static int ReadBatchSize(string log)
    {
        var record = log.Split('\n').Single(line => line.Contains("\"BatchSize\"", StringComparison.Ordinal));
        using var json = JsonDocument.Parse(record);
        return json.RootElement.GetProperty("State").GetProperty("BatchSize").GetInt32();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WebApiRunsItsTestsAndPublishesOnlySelectedFeatures(bool configured, bool qingTui)
    {
        var name = qingTui ? "Messaging.Api" : configured ? "Configured-Api" : "Orders.Api";
        var directory = await packages.GenerateAsync("zstack-webapi", name, configured, qingTui ? ["--qingtui"] : []);
        var source = Path.Combine(directory, "src");
        Assert.False(File.Exists(Path.Combine(source, "BackgroundJobs.cs")));
        Assert.False(File.Exists(Path.Combine(source, "appsettings.json")));
        var options = Path.Combine(source, "Configuration");
        Assert.Equal(configured, Directory.Exists(options));
        var program = await File.ReadAllTextAsync(Path.Combine(source, "Program.cs"), Token);
        Assert.Equal(configured, program.Contains("AddZStackDirectoryDefaults", StringComparison.Ordinal));
        List<string> libraries = ["ZStack.AspNetCore"];
        if (configured)
        {
            libraries.Add("ZStack.Configuration");
            var environment = Directory.CreateDirectory(Path.Combine(options, "environments", "Production"));
            await File.WriteAllTextAsync(Path.Combine(environment.FullName, "orders.ini"),
                "[Orders]\nDefaultStatus=ready", Token);
        }
        if (qingTui)
        {
            libraries.Add("ZStack.Caching");
            libraries.Add("ZStack.QingTui");
        }
        packages.CheckReferences(source, [.. libraries]);

        List<string> required = ["AuthorizationPreservesHttpSemantics", "ErrorsContainOnlyPublicDetails", "MissingOrderKeepsNotFound"];
        if (configured)
            required.Add("EmptyOrderStatusPreventsStartup");
        if (qingTui)
            required.Add("QingTuiClientResolvesOffline");
        await RunGeneratedTestsAsync(directory, name, [.. required]);

        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "src", "-c", "Release", "--no-restore", "-o", output);
        Assert.Equal(configured, Directory.Exists(Path.Combine(output, "Configuration")));
        Assert.False(File.Exists(Path.Combine(output, $"{name}.Tests.dll")));
        await packages.Dotnet.WithServerAsync(Path.Combine(output, $"{name}.dll"), async client =>
        {
            var health = await client.GetFromJsonAsync<JsonElement>("/api/health", Token);
            Assert.Equal("ok", health.GetProperty("status").GetString());
            var order = await client.GetFromJsonAsync<JsonElement>("/api/orders/1", Token);
            Assert.Equal(1, order.GetProperty("id").GetInt32());
            Assert.Equal(configured ? "ready" : "pending", order.GetProperty("status").GetString());

            using var invalid = await client.GetAsync("/api/orders/0", Token);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var error = await invalid.Content.ReadFromJsonAsync<JsonElement>(Token);
            Assert.Equal("validation_failed", error.GetProperty("code").GetString());
            foreach (var path in new[] { "/api/orders/2", "/protected", "/fault", "/api/examples/telemetry", "/hangfire", "/openapi/v1.json", "/openapi/default.json", "/scalar" })
            {
                using var missing = await client.GetAsync(path, Token);
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            }
        });
    }
}
