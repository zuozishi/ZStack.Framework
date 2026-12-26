using System.Net.Http.Json;
using System.Text.Json;

namespace ZStack.TemplateTests;

public sealed partial class TemplateTests
{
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
            await RunGeneratedTestsAsync(directory, name, "OrderDatabaseIsRegistered");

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
            var result = await client.GetFromJsonAsync<JsonElement>("/api/examples/sqlsugar", Token);
            Assert.Equal(1, result.GetProperty("value").GetInt32());
        }, "--environment=Development");
    }
}
