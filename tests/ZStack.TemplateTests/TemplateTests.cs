using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using static ZStack.TemplateTests.TemplatePackages;

namespace ZStack.TemplateTests;

public sealed class TemplateTests(TemplatePackages packages) : IClassFixture<TemplatePackages>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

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
        packages.CheckReferences(Path.Combine(directory, "src"), "ZStack.AspNetCore", "ZStack.QingTui",
            "ZStack.OpenTelemetry", "ZStack.OpenTelemetry.AspNetCore");
        var reports = Environment.GetEnvironmentVariable("ZSTACK_TEMPLATE_RESULTS") ?? directory;
        var report = $"Generated.{name}.{Framework}.trx";
        await packages.Dotnet.RunAsync(directory, "test", "-c", "Release", "--no-restore",
            "--results-directory", reports, "--logger", $"trx;LogFileName={report}");
        var tests = XDocument.Load(Path.Combine(reports, report)).Descendants()
            .Where(item => item.Name.LocalName == "UnitTestResult").ToList();
        Assert.Contains(tests, test => ((string?)test.Attribute("testName"))?.Contains("QingTuiClientResolvesOffline") == true);
        Assert.All(tests, test => Assert.Equal("Passed", (string?)test.Attribute("outcome")));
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
            packages.CheckJobReferences(directory, "memory", false, false, "ZStack.Configuration", "ZStack.QingTui");
            var run = await packages.Dotnet.RunAsync(directory, assembly, "--Jobs:RunOnce=true");
            Assert.Contains("Succeeded", run);
        }
        else
        {
            packages.CheckReferences(directory, "ZStack.Configuration", "ZStack.QingTui");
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
        var reports = Environment.GetEnvironmentVariable("ZSTACK_TEMPLATE_RESULTS") ?? directory;
        var report = $"Generated.{name}.{Framework}.trx";
        await packages.Dotnet.RunAsync(directory, "test", "-c", "Release", "--no-restore",
            "--results-directory", reports, "--logger", $"trx;LogFileName={report}");
        var counters = XDocument.Load(Path.Combine(reports, report)).Descendants()
            .Single(element => element.Name.LocalName == "Counters");
        Assert.Equal(dashboard ? 12 : 8, (int)counters.Attribute("passed")!);
        Assert.Equal((int)counters.Attribute("total")!, (int)counters.Attribute("passed")!);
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
    [InlineData("memory", false)]
    [InlineData("redis", false)]
    [InlineData("memory", true)]
    [InlineData("redis", true)]
    public async Task CacheIsOptInAndUsesSelectedBackend(string backend, bool web)
    {
        var name = (web ? "Orders." : "Import.") + backend;
        var directory = await packages.GenerateAsync(web ? "zstack-webapi" : "zstack-console",
            name, false, "--cache", backend, "--opentelemetry");
        List<string> expected = [web ? "ZStack.AspNetCore" : "ZStack.Configuration", "ZStack.Caching", "ZStack.OpenTelemetry"];
        if (web)
        {
            expected.Add("ZStack.OpenTelemetry.AspNetCore");
        }
        if (backend == "redis")
        {
            expected.Add("ZStack.Caching.Redis");
        }
        packages.CheckReferences(web ? Path.Combine(directory, "src") : directory, [.. expected]);
        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", web ? "src" : ".", "-c", "Release", "--no-restore", "-o", output);
        var app = Path.Combine(output, name + ".dll");
        List<string> options = [];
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
            libraries.Add("ZStack.QingTui");
        }
        packages.CheckReferences(source, [.. libraries]);

        var reports = Environment.GetEnvironmentVariable("ZSTACK_TEMPLATE_RESULTS") ?? directory;
        var report = $"Generated.{name}.{Framework}.trx";
        await packages.Dotnet.RunAsync(directory, "test", "-c", "Release", "--no-restore",
            "--results-directory", reports, "--logger", $"trx;LogFileName={report}");
        var counters = XDocument.Load(Path.Combine(reports, report)).Descendants()
            .Single(element => element.Name.LocalName == "Counters");
        Assert.True((int)counters.Attribute("passed")! >= (configured || qingTui ? 8 : 7));
        Assert.Equal((int)counters.Attribute("total")!, (int)counters.Attribute("passed")!);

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
            foreach (var path in new[] { "/api/orders/2", "/protected", "/fault", "/api/examples/telemetry", "/hangfire", "/openapi/v1.json", "/scalar" })
            {
                using var missing = await client.GetAsync(path, Token);
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            }
        });
    }
}
