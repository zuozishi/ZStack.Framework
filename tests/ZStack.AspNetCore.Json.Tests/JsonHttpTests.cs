using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using JsonDemo;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ZStack.AspNetCore.OpenApi;
using ZStack.AspNetCore.UnifyResult;
using ZStack.Serialization.Json;

namespace ZStack.AspNetCore.Json.Tests;

public sealed record Shipment(DateTime CreatedAt, DateTimeOffset? ShippedAt,
    [property: JsonConverter(typeof(UnixSecondsConverter))] DateTimeOffset Deadline,
    [property: JsonConverter(typeof(UnixSecondsConverter))] DateTime? CompletedAt = null);

[ApiController, Route("mvc")]
public sealed class ShipmentsController : ControllerBase
{
    [HttpPost]
    public Shipment Echo(Shipment shipment) => shipment;

    [HttpPost("wrapped"), UnifyResult]
    public Shipment Wrapped(Shipment shipment) => shipment;
}

public sealed class JsonHttpTests(JsonHost host) : IClassFixture<JsonHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/minimal")]
    [InlineData("/mvc")]
    [InlineData("/minimal/wrapped")]
    [InlineData("/mvc/wrapped")]
    public async Task Http_endpoints_apply_the_same_converters_to_inputs_and_outputs(string path)
    {
        using var input = new StringContent("""{"createdAt":"-1","shippedAt":1250,"deadline":"7"}""",
            Encoding.UTF8, "application/json");
        using var response = await host.Client.PostAsync(path, input, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonElement.Parse(await response.Content.ReadAsStringAsync(Token));
        if (path.EndsWith("/wrapped", StringComparison.Ordinal))
        {
            Assert.True(body.GetProperty("success").GetBoolean());
            body = body.GetProperty("result");
        }
        Assert.Equal(-1L, body.GetProperty("createdAt").GetInt64());
        Assert.Equal(1250L, body.GetProperty("shippedAt").GetInt64());
        Assert.Equal(7L, body.GetProperty("deadline").GetInt64());
    }

    [Theory]
    [InlineData("/minimal")]
    [InlineData("/mvc")]
    public async Task Invalid_timestamp_is_a_client_error_and_nullable_values_pass_through(string path)
    {
        using var invalid = new StringContent("""{"createdAt":9223372036854775807,"deadline":0}""",
            Encoding.UTF8, "application/json");
        using var error = await host.Client.PostAsync(path, invalid, Token);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        using var valid = new StringContent("""{"createdAt":1,"shippedAt":null,"deadline":0}""",
            Encoding.UTF8, "application/json");
        using var success = await host.Client.PostAsync(path, valid, Token);
        success.EnsureSuccessStatusCode();
        var body = JsonElement.Parse(await success.Content.ReadAsStringAsync(Token));
        Assert.Equal(JsonValueKind.Null, body.GetProperty("shippedAt").ValueKind);
    }

    [Fact]
    public async Task Reading_units_is_independent_of_writing_them_back()
    {
        using var input = new StringContent("""{"createdAt":-1,"shippedAt":1250,"deadline":7,"completedAt":"8"}""",
            Encoding.UTF8, "application/json");
        using var response = await host.Client.PostAsync("/units", input, Token);
        response.EnsureSuccessStatusCode();
        Assert.Equal("[-1,1250,7000,8000]", await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task OpenApi_example_matches_wire_types_including_nullable_and_property_overrides()
    {
        var json = JsonElement.Parse(await host.Client.GetStringAsync("/openapi/default.json", Token));
        var properties = json.GetProperty("components").GetProperty("schemas").GetProperty("Shipment")
            .GetProperty("properties");
        foreach (var (name, unit) in new[]
        {
            ("createdAt", "毫秒"), ("shippedAt", "毫秒"), ("deadline", "（秒）"), ("completedAt", "（秒）")
        })
        {
            var property = properties.GetProperty(name);
            Assert.Contains("integer", property.GetProperty("type").GetRawText());
            Assert.Equal("int64", property.GetProperty("format").GetString());
            Assert.Contains(unit, property.GetProperty("description").GetString());
        }
        Assert.Contains("null", properties.GetProperty("shippedAt").GetProperty("type").GetRawText());
        Assert.Contains("null", properties.GetProperty("completedAt").GetProperty("type").GetRawText());
        var query = json.GetProperty("paths").GetProperty("/search").GetProperty("get")
            .GetProperty("parameters")[0].GetProperty("schema");
        Assert.False(query.TryGetProperty("format", out var format) && format.GetString() == "int64");
    }
}

public sealed class JsonHost : IAsyncLifetime
{
    private readonly WebApplication _app;
    internal HttpClient Client { get; private set; } = null!;

    public JsonHost()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenApi:Environments:0"] = "Production"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(ShipmentsController).Assembly);
        builder.Services.AddZStackJson(options => options.UnixTimeUnit = UnixTimeUnit.Milliseconds);
        builder.Services.AddZStackUnifyResult();
        builder.Services.AddZStackOpenApi(builder.Configuration.GetSection("OpenApi"));
        builder.Services.ConfigureAll<OpenApiOptions>(options => options.AddSchemaTransformer<TimeSchemaTransformer>());
        _app = builder.Build();
        _app.MapControllers();
        _app.MapPost("/minimal", (Shipment shipment) => shipment);
        _app.MapGet("/search", (DateTime after) => after.Year);
        _app.MapPost("/units", (Shipment shipment) => new long[]
        {
            new DateTimeOffset(shipment.CreatedAt).ToUnixTimeMilliseconds(),
            shipment.ShippedAt!.Value.ToUnixTimeMilliseconds(),
            shipment.Deadline.ToUnixTimeMilliseconds(),
            new DateTimeOffset(shipment.CompletedAt!.Value).ToUnixTimeMilliseconds()
        });
        _app.MapPost("/minimal/wrapped", (Shipment shipment) => shipment).WithZStackUnifyResult();
        _app.MapZStackOpenApi();
    }

    public async ValueTask InitializeAsync()
    {
        await _app.StartAsync(TestContext.Current.CancellationToken);
        Client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(_app.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        await _app.DisposeAsync();
    }
}
