using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ZStack.TemplateTests;

public sealed partial class TemplateTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PublishedOrderContractUsesOnlySelectedAdapters(bool exceptions, bool unify)
    {
        var combined = exceptions && unify;
        var name = combined ? "Orders.Combined" : exceptions ? "Orders.Exceptions" : "Orders.Unified";
        List<string> switches = [];
        List<string> libraries = ["ZStack.AspNetCore"];
        if (exceptions)
        {
            switches.Add("--exceptions");
            libraries.AddRange(["ZStack.Exceptions", "ZStack.AspNetCore.Exceptions"]);
        }
        if (unify)
        {
            switches.Add("--unify-result");
            libraries.Add("ZStack.AspNetCore.UnifyResult");
        }
        if (combined)
        {
            switches.Add("--scalar");
            libraries.AddRange(["ZStack.AspNetCore.OpenApi", "ZStack.AspNetCore.Scalar"]);
        }
        var directory = await packages.GenerateAsync("zstack-webapi", name, false, [.. switches]);
        packages.CheckReferences(Path.Combine(directory, "src"), [.. libraries]);
        await RunGeneratedTestsAsync(directory, name, "MissingOrderKeepsNotFound");

        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", "src", "-c", "Release", "--no-restore", "-o", output);
        await packages.Dotnet.WithServerAsync(Path.Combine(output, name + ".dll"), async client =>
        {
            var health = await client.GetFromJsonAsync<JsonElement>("/api/health", Token);
            Assert.Equal("ok", health.GetProperty("status").GetString());
            Assert.False(health.TryGetProperty("result", out _));

            var order = await client.GetFromJsonAsync<JsonElement>("/api/orders/1", Token);
            Assert.Equal(unify, order.TryGetProperty("result", out var wrapped));
            Assert.Equal(1, (unify ? wrapped : order).GetProperty("id").GetInt32());

            using var missing = await client.GetAsync("/api/orders/2", Token);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal(unify ? "application/json" : "application/problem+json",
                missing.Content.Headers.ContentType?.MediaType);
            var error = await missing.Content.ReadFromJsonAsync<JsonElement>(Token);
            Assert.Equal(exceptions ? 10001 : 404, error.GetProperty("code").GetInt32());
            Assert.False(string.IsNullOrEmpty(error.GetProperty("traceId").GetString()));
            if (exceptions)
            {
                Assert.Equal("Order not found", error.GetProperty(unify ? "message" : "detail").GetString());
            }
            if (unify)
            {
                Assert.False(error.GetProperty("success").GetBoolean());
                Assert.False(error.TryGetProperty("detail", out _));
            }
            if (combined)
            {
                var doc = await client.GetFromJsonAsync<JsonElement>("/openapi/default.json", Token);
                var responses = doc.GetProperty("paths").GetProperty("/api/orders/{id}")
                    .GetProperty("get").GetProperty("responses");
                foreach (var status in new[] { "200", "400", "404" })
                {
                    var content = responses.GetProperty(status).GetProperty("content");
                    Assert.False(content.TryGetProperty("application/problem+json", out _));
                    var schema = content.GetProperty("application/json").GetProperty("schema");
                    if (schema.TryGetProperty("$ref", out var reference))
                    {
                        var key = reference.GetString()!.Split('/')[^1];
                        schema = doc.GetProperty("components").GetProperty("schemas").GetProperty(key);
                    }
                    var fields = schema.GetProperty("properties");
                    foreach (var field in new[] { "code", "success", "result", "message", "extras", "traceId" })
                    {
                        Assert.True(fields.TryGetProperty(field, out _), $"Missing {field} for HTTP {status}");
                    }
                }
            }
        }, "--environment=Development");
    }
}
