using System.Net.Http.Json;
using System.Text.Json;

namespace ZStack.TemplateTests;

public sealed partial class TemplateTests
{
    [Fact]
    public void SharedTemplateOptionsMatch() => packages.CheckCommonOptions();

    [Theory]
    [InlineData("--hangfire", "true")]
    [InlineData("--hangfire-dashboard", "true")]
    public async Task EnablesMemoryJobs(string option, string value)
    {
        var dashboard = option == "--hangfire-dashboard";
        var name = dashboard ? "DashboardOnly" : "ExplicitJobs";
        var root = await packages.GenerateAsync("zstack-webapi", name, false, option, value);
        packages.CheckJobReferences(Path.Combine(root, "src"), "memory", false, dashboard, "ZStack.AspNetCore");
        await RunGeneratedTestsAsync(root, name, dashboard
            ? ["HeartbeatRunsInIsolatedStorage", "OnlyJobReadersSeeRecurringJobs"]
            : ["HeartbeatRunsInIsolatedStorage"]);
    }

    [Theory]
    [InlineData("zstack-console", "ExplicitOff")]
    [InlineData("zstack-webapi", "ExplicitOffApi")]
    public async Task ExplicitlyDisabled(string template, string name)
    {
        var root = await packages.GenerateAsync(template, name, false,
            "--hangfire", "false", "--serilog", "false", "--qingtui", "false");
        var web = template == "zstack-webapi";
        var src = web ? Path.Combine(root, "src") : root;
        packages.CheckReferences(src, web ? "ZStack.AspNetCore" : "ZStack.Configuration");
        foreach (var file in new[] { "HANGFIRE.md", "SERILOG.md", "QINGTUI.md" })
            Assert.False(File.Exists(Path.Combine(root, file)));
        Assert.False(File.Exists(Path.Combine(src, "BackgroundJobs.cs")));
        await packages.Dotnet.RunAsync(root, "build", "-c", "Release", "--no-restore", "-warnaserror");
        var app = Path.Combine(src, "bin", "Release", TemplatePackages.Framework, name + ".dll");
        if (web)
        {
            await packages.Dotnet.WithServerAsync(app, async client =>
            {
                using var health = await client.GetAsync("/api/health", Token);
                health.EnsureSuccessStatusCode();
            });
        }
        else
        {
            var log = await packages.Dotnet.RunAsync(root, app, "--Logging:Console:FormatterName=json");
            Assert.Equal(100, ReadBatchSize(log));
        }
    }

    [Theory]
    [InlineData("--json", "ZStack.Serialization.Json")]
    [InlineData("--options", "ZStack.Options")]
    [InlineData("--yaml", "ZStack.Configuration.Yaml")]
    [InlineData("--query-cache", "ZStack.SqlSugar.Caching")]
    [InlineData("--snowflake", "ZStack.Ids")]
    public async Task SingleFeature(string option, string library)
    {
        foreach (var web in new[] { false, true })
        {
            var name = (web ? "Api" : "Job") + option.Replace("-", "");
            var root = await packages.GenerateAsync(web ? "zstack-webapi" : "zstack-console", name, false, option);
            var src = web ? Path.Combine(root, "src") : root;
            var project = await File.ReadAllTextAsync(Path.Combine(src, name + ".csproj"), Token);
            var expected = web && option == "--json" ? "ZStack.AspNetCore.Json" : library;
            foreach (var package in new[] { "ZStack.Serialization.Json", "ZStack.AspNetCore.Json",
                "ZStack.Options", "ZStack.Configuration.Yaml", "ZStack.SqlSugar.Caching", "ZStack.Ids" })
            {
                Assert.Equal(package == expected, project.Contains($"Include=\"{package}\"", StringComparison.Ordinal));
            }
            await packages.Dotnet.RunAsync(root, "build", "-c", "Release", "--no-restore", "-warnaserror");
            if (option == "--snowflake")
            {
                if (web)
                    await RunGeneratedTestsAsync(root, name, "GeneratesPositiveId");
                var app = Path.Combine(src, "bin", "Release", TemplatePackages.Framework, name + ".dll");
                await packages.Dotnet.RunAsync(root, 1, app);
                await packages.Dotnet.RunAsync(root, 1, app, "--Ids:WorkerId=1024");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CombinedFeatures(bool web)
    {
        var name = web ? "Feature.Api" : "Feature.Import";
        var directory = await packages.GenerateAsync(web ? "zstack-webapi" : "zstack-console", name,
            false, "--yaml", "--options", "--json", "--query-cache", "--snowflake");
        var src = web ? Path.Combine(directory, "src") : directory;
        var yaml = Path.Combine(src, "Configuration", "defaults", "features.yaml");
        await File.WriteAllTextAsync(yaml, "Ids:\n  WorkerId: 7\n", Token);
        if (web)
            await RunGeneratedTestsAsync(directory, name, "OrderDatabaseIsRegistered", "GeneratesPositiveId", "CacheReusesGeneratedValue");

        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", web ? "src" : ".", "-c", "Release", "--no-restore", "-o", output);
        var app = Path.Combine(output, name + ".dll");
        if (!web)
        {
            var log = await packages.Dotnet.RunAsync(directory, app);
            Assert.Contains("SqlSugar | provider=Sqlite value=1", log);
            Assert.Matches(@"Snowflake \| id=[1-9]\d+", log);
            Assert.Contains("{\"now\":", log);
            await packages.Dotnet.RunAsync(directory, 1, app, "--Import:BatchSize=0");
            return;
        }
        await packages.Dotnet.WithServerAsync(app, async client =>
        {
            var time = await client.GetFromJsonAsync<JsonElement>("/api/examples/time", Token);
            Assert.True(time.GetProperty("now").GetInt64() > 0);
            using var id = await client.PostAsync("/api/examples/id", null, Token);
            Assert.True(long.Parse(await id.Content.ReadAsStringAsync(Token)) > 0);
            var cache = await client.GetFromJsonAsync<JsonElement>("/api/examples/cache", Token);
            Assert.False(string.IsNullOrEmpty(cache.GetProperty("generatedAt").ToString()));
            var result = await client.GetFromJsonAsync<JsonElement>("/api/examples/sqlsugar", Token);
            Assert.Equal(1, result.GetProperty("value").GetInt32());
        }, "--environment=Development");
    }
}
