using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using static ZStack.TemplateTests.TemplatePackages;

namespace ZStack.TemplateTests;

public sealed class TemplateTests(TemplatePackages packages) : IClassFixture<TemplatePackages>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConsoleLoadsDefaultsAndRejectsInvalidInputAfterPublish()
    {
        const string name = "Import.Job";
        var directory = await packages.GenerateAsync("zstack-console", name);
        packages.CheckReferences(directory, "ZStack.Configuration");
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

    private static int ReadBatchSize(string log)
    {
        var record = log.Split('\n').Single(line => line.Contains("\"BatchSize\"", StringComparison.Ordinal));
        using var json = JsonDocument.Parse(record);
        return json.RootElement.GetProperty("State").GetProperty("BatchSize").GetInt32();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WebApiRunsItsTestsAndPublishesOnlySelectedFeatures(bool configured)
    {
        var name = configured ? "Configured-Api" : "Orders.Api";
        var directory = await packages.GenerateAsync("zstack-webapi", name, configured);
        var source = Path.Combine(directory, "src");
        var options = Path.Combine(source, "Configuration");
        Assert.Equal(configured, Directory.Exists(options));
        var program = await File.ReadAllTextAsync(Path.Combine(source, "Program.cs"), Token);
        Assert.Equal(configured, program.Contains("AddZStackDirectoryDefaults", StringComparison.Ordinal));
        if (configured)
        {
            packages.CheckReferences(source, "ZStack.AspNetCore", "ZStack.Configuration");
            var environment = Directory.CreateDirectory(Path.Combine(options, "environments", "Production"));
            await File.WriteAllTextAsync(Path.Combine(environment.FullName, "orders.ini"),
                "[Orders]\nDefaultStatus=ready", Token);
        }
        else
        {
            packages.CheckReferences(source, "ZStack.AspNetCore");
        }

        var reports = Environment.GetEnvironmentVariable("ZSTACK_TEMPLATE_RESULTS") ?? directory;
        var report = $"Generated.{name}.{Framework}.trx";
        await packages.Dotnet.RunAsync(directory, "test", "-c", "Release", "--no-restore",
            "--results-directory", reports, "--logger", $"trx;LogFileName={report}");
        var counters = XDocument.Load(Path.Combine(reports, report)).Descendants()
            .Single(element => element.Name.LocalName == "Counters");
        Assert.True((int)counters.Attribute("passed")! >= (configured ? 8 : 7));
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
            foreach (var path in new[] { "/api/orders/2", "/protected", "/fault", "/hangfire", "/openapi/v1.json", "/scalar" })
            {
                using var missing = await client.GetAsync(path, Token);
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            }
        });
    }
}
