using System.Text.Json;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.AspNetCore.UnifyResult.Tests;

public sealed class OpenApiTests(UnifyHost host) : IClassFixture<UnifyHost>
{
    [Fact]
    public void Api_descriptions_match_the_selected_contract()
    {
        var descriptions = host.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items.SelectMany(g => g.Items).ToArray();

        ApiResponseType Response(string path, int status = 200) => descriptions
            .Single(d => d.RelativePath == path).SupportedResponseTypes.Single(r => r.StatusCode == status);

        Assert.Equal(typeof(RESTfulResult<Order>), Response("orders/created", 201).Type);
        Assert.Equal(typeof(RESTfulResult<Order>), Response("minimal/created", 201).Type);
        Assert.Equal(typeof(RESTfulResult<Order>), Response("orders/wrapped").Type);
        Assert.Equal(typeof(RESTfulResult<Order>), Response("minimal/duplicate").Type);
        Assert.Equal(typeof(RESTfulResult<object>), Response("orders/validate", 400).Type);
        Assert.Equal(typeof(RESTfulResult<object>), Response("orders/missing", 404).Type);
        Assert.Equal(typeof(ShortResult<Order>), Response("orders/named").Type);
        Assert.Equal(typeof(ShortResult<Order>), Response("minimal/named").Type);
        Assert.Equal(typeof(Order), Response("orders/raw").Type);
        Assert.Equal(typeof(Order), Response("minimal/excluded").Type);
        Assert.Equal(typeof(string), Response("minimal/string").Type);
        Assert.Equal(typeof(string), Response("orders/string").Type);
        Assert.Equal(typeof(IAsyncEnumerable<Order>), Response("orders/stream").Type);
        Assert.Equal(typeof(void), Response("orders/empty", 204).Type);
    }

    [Fact]
    public async Task Document_has_typed_JSON_models_for_MVC_and_Minimal_API()
    {
        var json = JsonElement.Parse(await host.Client.GetStringAsync("/openapi/default.json", TestContext.Current.CancellationToken));
        var schemas = json.GetProperty("components").GetProperty("schemas");
        var paths = json.GetProperty("paths");
        JsonElement Schema(string path, string status)
        {
            var content = paths.GetProperty(path).GetProperty("get").GetProperty("responses")
                .GetProperty(status).GetProperty("content");
            Assert.False(content.TryGetProperty("application/problem+json", out _));
            var schema = content.GetProperty("application/json").GetProperty("schema");
            return schema.TryGetProperty("$ref", out var link)
                ? schemas.GetProperty(link.GetString()!.Split('/')[^1]) : schema;
        }

        foreach (var (path, status) in new[]
                 {
                     ("/orders/created", "201"), ("/minimal/created", "201"), ("/minimal", "200"),
                     ("/orders/validate", "400"), ("/orders/missing", "404")
                 })
        {
            Assert.Equal(["code", "extras", "message", "result", "success", "traceId"],
                Schema(path, status).GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        }
        Assert.True(Schema("/minimal/named", "200").GetProperty("properties").TryGetProperty("data", out _));
        Assert.False(Schema("/orders/raw", "200").GetProperty("properties").TryGetProperty("success", out _));
    }
}
