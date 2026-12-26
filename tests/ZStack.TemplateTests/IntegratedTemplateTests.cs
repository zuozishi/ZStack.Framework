using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ZStack.TemplateTests;

public sealed partial class TemplateTests
{
    [Fact]
    public async Task CombinedAdaptersSupportSqlSugarEventBusAndAnInMemoryWorker()
    {
        const string name = "Orders.Worker";
        var directory = await packages.GenerateAsync("zstack-console", name, false,
            "--sqlsugar", "--eventbus", "--opentelemetry", "--hangfire");
        packages.CheckReferences(directory, "ZStack.Configuration", "ZStack.SqlSugar", "ZStack.Messaging.EasyNetQ",
            "ZStack.OpenTelemetry", "ZStack.Hangfire", "ZStack.Hangfire.Console");
        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "-c", "Release", "--no-restore", "-o", output);
        var args = new[] { Path.Combine(output, name + ".dll"), "--Jobs:RunOnce=true" };
        var log = await packages.Dotnet.RunAsync(output, args);
        Assert.Contains("SqlSugar | provider=Sqlite value=1", log);
        Assert.Contains("Succeeded", log);
        Assert.DoesNotContain("published=1", log);
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RabbitMqPort)))
        {
            var live = await packages.Dotnet.RunWithEnvironmentAsync(output, RabbitMqEnvironment(),
                [.. args, "--EventBusDemo:Publish=true"]);
            Assert.Contains("SqlSugar | provider=Sqlite value=1", live);
            Assert.Contains("EventBusDemo | published=1 received=1", live);
            Assert.Contains("Succeeded", live);
        }
    }

    [Fact]
    public async Task CombinedAdaptersExposeDevelopmentRoutesWithoutChangingOrdersOrHealth()
    {
        const string name = "Orders.Integrated";
        var directory = await packages.GenerateAsync("zstack-webapi", name, true,
            "--sqlsugar", "--eventbus", "--exceptions", "--unify-result", "--scalar", "--cache", "memory",
            "--opentelemetry", "--serilog");
        packages.CheckReferences(Path.Combine(directory, "src"), "ZStack.AspNetCore", "ZStack.Configuration",
            "ZStack.Exceptions", "ZStack.AspNetCore.Exceptions", "ZStack.AspNetCore.UnifyResult",
            "ZStack.SqlSugar", "ZStack.Messaging.EasyNetQ", "ZStack.AspNetCore.OpenApi", "ZStack.AspNetCore.Scalar",
            "ZStack.Caching", "ZStack.OpenTelemetry", "ZStack.OpenTelemetry.AspNetCore", "ZStack.Logging.Serilog");
        await RunGeneratedTestsAsync(directory, name, "OrderDatabaseIsRegistered");

        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "src", "-c", "Release", "--no-restore", "-o", output);
        var app = Path.Combine(output, name + ".dll");
        await packages.Dotnet.WithServerAsync(app, async client =>
        {
            var database = await client.GetFromJsonAsync<JsonElement>("/api/examples/sqlsugar", Token);
            Assert.Equal(1, database.GetProperty("value").GetInt32());
            using var offline = await client.PostAsync("/api/examples/eventbus", null, Token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, offline.StatusCode);
            var health = await client.GetFromJsonAsync<JsonElement>("/api/health", Token);
            Assert.Equal("ok", health.GetProperty("status").GetString());
            using var missing = await client.GetAsync("/api/orders/2", Token);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            var error = await missing.Content.ReadFromJsonAsync<JsonElement>(Token);
            Assert.Equal(10001, error.GetProperty("code").GetInt32());
            var spec = await client.GetFromJsonAsync<JsonElement>("/openapi/default.json", Token);
            var paths = spec.GetProperty("paths");
            var post = paths.GetProperty("/api/examples/eventbus").GetProperty("post").GetProperty("responses");
            Assert.True(post.TryGetProperty("202", out _));
            Assert.True(post.TryGetProperty("503", out _));
            Assert.True(paths.GetProperty("/api/examples/sqlsugar").TryGetProperty("get", out _));
        }, "--environment=Development");
    }
}
