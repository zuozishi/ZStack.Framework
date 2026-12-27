using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZStack.AspNetCore.Scalar;

namespace ZStack.AspNetCore.OpenApi.Tests;

public sealed class OpenApiTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly string[] Endpoints =
    [
        "/openapi/default.json", "/scalar", "/scalar/", "/scalar/default", "/scalar/scalar.js",
        "/scalar/scalar.aspnetcore.js", "/scalar/favicon.svg"
    ];

    [Theory]
    [InlineData("Development", false, "{}")]
    [InlineData("Development", true, "{\"Enable\":false}")]
    [InlineData("Production", true, "{}")]
    [InlineData("Staging", true, "{\"EnableScalar\":true}")]
    [InlineData("Development", true, "{\"Environments\":[\"Staging\"]}")]
    public async Task Disabled_or_unmapped_documentation_returns_404(string environment, bool map, string json)
    {
        await using var app = Build(json, environment);
        if (map)
        {
            app.MapZStackOpenApi();
            app.MapZStackScalar();
        }
        await app.StartAsync(Token);
        using var client = Connect(app);
        foreach (var path in Endpoints)
        {
            using var response = await client.GetAsync(path, Token);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        Assert.Equal("healthy", await client.GetStringAsync("/health", Token));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "{\"EnableScalar\":false}")]
    public async Task OpenApi_alone_maps_only_the_default_document(bool mapScalar, string? json)
    {
        await using var app = Build(json);
        app.MapZStackOpenApi();
        if (mapScalar)
        {
            app.MapZStackScalar();
        }
        await app.StartAsync(Token);
        using var client = Connect(app);
        var document = JsonElement.Parse(await client.GetStringAsync("/openapi/default.json", Token));
        Assert.Equal("默认", document.GetProperty("info").GetProperty("title").GetString());
        Assert.Equal("/health", Assert.Single(document.GetProperty("paths").EnumerateObject()).Name);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/openapi/orders.json", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/scalar", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/scalar/scalar.js", Token)).StatusCode);
    }

    [Fact]
    public async Task Controllers_and_minimal_APIs_share_groups_without_leaking_into_other_documents()
    {
        await using var app = Build("""
            {"Enable":true,"EnableScalar":true,"Groups":{"default":"ZStack API","Orders":"订单"}}
            """, configure: services => services.AddOpenApi("private"));
        app.MapZStackOpenApi();
        app.MapZStackScalar();
        await app.StartAsync(Token);
        using var client = Connect(app);
        var main = JsonElement.Parse(await client.GetStringAsync("/openapi/default.json", Token));
        Assert.Equal("ZStack API", main.GetProperty("info").GetProperty("title").GetString());
        Assert.Equal("/health", Assert.Single(main.GetProperty("paths").EnumerateObject()).Name);
        var orders = JsonElement.Parse(await client.GetStringAsync("/openapi/orders.json", Token));
        Assert.Equal("订单", orders.GetProperty("info").GetProperty("title").GetString());
        Assert.Equal(["/orders", "/orders/count"],
            orders.GetProperty("paths").EnumerateObject().Select(path => path.Name).Order());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/openapi/private.json", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/scalar/private", Token)).StatusCode);
    }

    [Theory]
    [InlineData("/docs", "/docs/ui")]
    [InlineData("/docs/specs", "/docs")]
    public async Task Nested_paths_and_legacy_group_links_respect_the_route_group(string documentPath, string scalarPath)
    {
        await using var app = Build($$$"""
            {"DocumentPath":"{{{documentPath}}}","ScalarPath":"{{{scalarPath}}}","Groups":{"Order.v2":"Orders"}}
            """);
        var routes = app.MapGroup("/internal");
        routes.MapZStackScalar();
        routes.MapZStackOpenApi();
        await app.StartAsync(Token);
        using var client = Connect(app);
        var ui = $"/internal{scalarPath}";
        var json = $"internal{documentPath}/Order.v2.json";
        var main = await client.GetStringAsync(ui + "/", Token);
        Assert.Contains($"\"url\":\"{json}\"", main);
        Assert.Contains("default.json", main);
        var selected = await client.GetStringAsync(ui + "/order.V2", Token);
        Assert.Contains($"\"url\":\"{json}\"", selected);
        Assert.DoesNotContain("default.json", selected);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(json, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ui + "/unknown", Token)).StatusCode);
    }

    [Fact]
    public async Task Mapping_twice_fails_before_ambiguous_routes_are_added()
    {
        var services = new ServiceCollection();
        services.AddZStackOpenApi();
        Assert.Throws<InvalidOperationException>(() => services.AddZStackOpenApi());
        await using var app = Build();
        app.MapZStackOpenApi();
        app.MapZStackScalar();
        Assert.Throws<InvalidOperationException>(() => app.MapZStackOpenApi());
        Assert.Throws<InvalidOperationException>(() => app.MapZStackScalar());
        await app.StartAsync(Token);
        using var client = Connect(app);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/default.json", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/scalar/", Token)).StatusCode);
    }

    [Fact]
    public async Task Missing_policy_or_conflicting_asset_name_is_rejected_on_mapping()
    {
        await using var missing = Build("""{"AuthorizationPolicy":"missing"}""", authentication: true);
        Assert.Throws<InvalidOperationException>(() => missing.MapZStackOpenApi());
        Assert.Throws<InvalidOperationException>(() => missing.MapZStackScalar());
        await using var conflict = Build("""{"Groups":{"Scalar.JS":"script"}}""");
        conflict.MapZStackOpenApi();
        Assert.Throws<InvalidOperationException>(() => conflict.MapZStackScalar());
    }

    [Fact]
    public async Task Scalar_requires_a_local_document_endpoint()
    {
        await using var app = Build();
        app.MapZStackScalar();
        var routes = (IEndpointRouteBuilder)app;
        var error = Assert.Throws<InvalidOperationException>(() =>
            routes.DataSources.SelectMany(source => source.Endpoints).ToList());
        Assert.Contains("MapZStackOpenApi", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Host_fallback_and_default_authorization_also_protect_assets(bool fallback)
    {
        await using var app = Build(authentication: true, configure: services =>
            services.AddAuthorization(options =>
            {
                if (fallback)
                {
                    options.FallbackPolicy = options.DefaultPolicy;
                }
            }));
        var group = app.MapGroup("");
        if (!fallback)
        {
            group.RequireAuthorization();
        }
        group.MapZStackOpenApi();
        group.MapZStackScalar();
        await app.StartAsync(Token);
        using var client = Connect(app);
        foreach (var path in Endpoints)
        {
            using var response = await client.GetAsync(path, Token);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Environment_and_named_policy_protect_the_document_redirect_page_and_assets()
    {
        const string configuration = """
            {"Environments":["Staging","Production"],"AuthorizationPolicy":"docs"}
            """;
        await using var app = Build(configuration, "Production", authentication: true);
        app.MapZStackOpenApi().AllowAnonymous();
        app.MapZStackScalar().AllowAnonymous();
        await app.StartAsync(Token);
        using var client = Connect(app);
        foreach (var path in Endpoints)
        {
            using var response = await client.GetAsync(path, Token);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        client.DefaultRequestHeaders.Add("Test-Role", "guest");
        foreach (var path in Endpoints)
        {
            using var response = await client.GetAsync(path, Token);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        client.DefaultRequestHeaders.Remove("Test-Role");
        client.DefaultRequestHeaders.Add("Test-Role", "reader");
        foreach (var path in Endpoints)
        {
            using var response = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, Token);
            Assert.Equal(path == "/scalar" ? HttpStatusCode.Found : HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task Hosts_keep_independent_groups_and_environment_rules()
    {
        await using var first = Build("""{"Groups":{"orders":"订单"}}""");
        await using var second = Build("""{"Groups":{"default":"健康"},"Environments":["staging"]}""", "Staging");
        first.MapZStackScalar();
        first.MapZStackOpenApi();
        second.MapZStackOpenApi();
        second.MapZStackScalar();
        await first.StartAsync(Token);
        await second.StartAsync(Token);
        using var client = Connect(first);
        using var other = Connect(second);
        var firstDoc = JsonElement.Parse(await client.GetStringAsync("/openapi/default.json", Token));
        var secondDoc = JsonElement.Parse(await other.GetStringAsync("/openapi/default.json", Token));
        Assert.Equal("默认", firstDoc.GetProperty("info").GetProperty("title").GetString());
        Assert.Equal("健康", secondDoc.GetProperty("info").GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/orders.json", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/openapi/orders.json", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/scalar/orders", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/scalar/orders", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/scalar/", Token)).StatusCode);
    }

    [Theory]
    [InlineData("""{"Enable":"invalid"}""")]
    [InlineData("""{"Groups":{"../foreign":"外部"}}""")]
    [InlineData("""{"Groups":{"x":" "}}""")]
    [InlineData("""{"Groups":{"x":{"title":"name"}}}""")]
    [InlineData("""{"Environments":"Production"}""")]
    [InlineData("""{"Environments":null}""")]
    [InlineData("""{"Environments":[]}""")]
    [InlineData("""{"Environments":["Test","test"]}""")]
    [InlineData("""{"Environments":["*"]}""")]
    [InlineData("""{"AuthorizationPolicy":" "}""")]
    [InlineData("""{"AuthorizationPolicy":null}""")]
    [InlineData("""{"DocumentPath":"https://example.invalid/docs"}""")]
    [InlineData("""{"DocumentPath":"//example.invalid/docs"}""")]
    [InlineData("""{"ScalarPath":"/docs/../other"}""")]
    [InlineData("""{"ScalarPath":"/openapi"}""")]
    [InlineData("""{"Unknown":"sensitive-value"}""")]
    public void Rejects_malformed_settings_without_echoing_values(string json)
    {
        var error = Assert.Throws<OptionsValidationException>(() => new ServiceCollection().AddZStackOpenApi(Section(json)));
        Assert.DoesNotContain("sensitive-value", error.ToString());
    }

    [Fact]
    public async Task Scalar_serves_local_assets_and_the_group_selector_under_PathBase()
    {
        await using var app = Build("""
            {"Groups":{"default":"Public","orders":"Orders"},"ScalarPath":"/docs/ui","DocumentPath":"/specs"}
            """, pathBase: "/gateway");
        app.MapZStackOpenApi();
        app.MapZStackScalar();
        await app.StartAsync(Token);
        using var client = Connect(app);
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test-credential");
        using var redirect = await client.GetAsync("/gateway/docs/ui?access_token=test-credential", Token);
        Assert.Equal(HttpStatusCode.Found, redirect.StatusCode);
        var pageUri = new Uri(redirect.RequestMessage!.RequestUri!, redirect.Headers.Location!);
        Assert.Equal("/gateway/docs/ui/", pageUri.AbsolutePath);
        Assert.Empty(pageUri.Query);

        using var page = await client.GetAsync(pageUri, Token);
        page.EnsureSuccessStatusCode();
        var html = await page.Content.ReadAsStringAsync(Token);
        Assert.Contains(Uri.EscapeDataString("/docs/ui/"), html);
        Assert.Contains("\"title\":\"Public\",\"url\":\"specs/default.json\",\"default\":true", html);
        Assert.Contains("\"title\":\"Orders\",\"url\":\"specs/orders.json\"", html);
        Assert.Contains("\"persistAuth\":false", html);
        Assert.Contains("\"telemetry\":false", html);
        Assert.Contains("\"agent\":{\"disabled\":true}", html);
        Assert.DoesNotContain("test-credential", html);
        Assert.DoesNotContain("http", html, StringComparison.OrdinalIgnoreCase);
        var policy = Assert.Single(page.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("connect-src 'self'", policy);
        var nonce = Regex.Match(html, "nonce=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(nonce);
        Assert.Contains($"'nonce-{nonce}'", policy);
        Assert.DoesNotContain(nonce, await client.GetStringAsync(pageUri, Token));
        Assert.True(page.Headers.CacheControl?.NoStore);
        foreach (var script in new[] { "scalar.js", "scalar.aspnetcore.js" })
        {
            Assert.Contains($"src=\"{script}\"", html);
            using var asset = await client.GetAsync(new Uri(pageUri, script), HttpCompletionOption.ResponseHeadersRead, Token);
            asset.EnsureSuccessStatusCode();
            Assert.Equal("text/javascript", asset.Content.Headers.ContentType?.MediaType);
        }
        var document = JsonElement.Parse(await client.GetStringAsync("/gateway/specs/orders.json", Token));
        Assert.EndsWith("/gateway", document.GetProperty("servers")[0].GetProperty("url").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/gateway/scalar", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/gateway/openapi/default.json", Token)).StatusCode);
    }

    [Fact]
    public async Task Generic_array_responses_have_valid_schema_names_and_resolvable_references()
    {
        await using var app = Build();
        app.MapGet("/list", () => new Envelope<Entry[]>([new Entry(1)]));
        app.MapZStackOpenApi();
        await app.StartAsync(Token);

        using var client = Connect(app);
        var document = JsonElement.Parse(await client.GetStringAsync("/openapi/default.json", Token));
        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.All(schemas.EnumerateObject(), schema => Assert.Matches("^[A-Za-z0-9._-]+$", schema.Name));
        var reference = document.GetProperty("paths").GetProperty("/list").GetProperty("get")
            .GetProperty("responses").GetProperty("200").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
        var envelope = schemas.GetProperty(reference!.Split('/')[^1]);
        var result = envelope.GetProperty("properties").GetProperty("result");
        var itemRef = result.GetProperty("items").GetProperty("$ref").GetString();
        var item = schemas.GetProperty(itemRef!.Split('/')[^1]);
        Assert.True(item.GetProperty("properties").TryGetProperty("id", out _));
    }

    private sealed record Envelope<T>(T Result);
    private sealed record Entry(int Id);

    private static IConfigurationSection Section(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("{\"OpenApi\":" + json + "}"));
        return new ConfigurationBuilder().AddJsonStream(stream).Build().GetSection("OpenApi");
    }

    private static WebApplication Build(string? json = null, string environment = "Development",
        string? pathBase = null, bool authentication = false, Action<IServiceCollection>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(OrdersController).Assembly);
        if (authentication)
        {
            builder.Services.AddAuthentication("Test")
                .AddScheme<AuthenticationSchemeOptions, TestAuthentication>("Test", null);
            builder.Services.AddAuthorization(options =>
                options.AddPolicy("docs", policy => policy.RequireRole("reader")));
        }
        configure?.Invoke(builder.Services);
        builder.Services.AddZStackOpenApi(json is null ? null : Section(json));
        var app = builder.Build();
        if (pathBase is not null)
        {
            app.UsePathBase(pathBase);
        }
        app.UseRouting();
        if (authentication)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }
        app.MapControllers();
        app.MapGet("/health", () => "healthy");
        app.MapGet("/orders/count", () => 0).WithGroupName("orders");
        app.MapGet("/private", () => "private").WithGroupName("private");
        return app;
    }

    private static HttpClient Connect(WebApplication app) =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = new Uri(app.Urls.Single())
        };

    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("Test-Role", out var role))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, role.ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}

[ApiController]
[ApiExplorerSettings(GroupName = "orders")]
public sealed class OrdersController : ControllerBase
{
    [HttpGet("/orders")]
    public string[] Get() => [];
}
