using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
#if (DirectoryConfiguration)
using Microsoft.Extensions.Options;
#endif
using Xunit;

public sealed class OrdersApiTests : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly WebApplication _app;
    private HttpClient _client = null!;

    public OrdersApiTests()
    {
        var builder = OrdersApplication.CreateBuilder([]);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthentication>("Test", null);
        builder.Services.AddAuthorization();

        _app = OrdersApplication.Build(builder);
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapGet("/protected", () => "ok").RequireAuthorization(policy => policy.RequireRole("reader"));
        _app.MapGet("/fault", Fail);
    }

    public async ValueTask InitializeAsync()
    {
        await _app.StartAsync(Token);
        _client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(_app.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    [Fact]
    public async Task HealthAndOrderAreAvailable()
    {
        var health = await _client.GetFromJsonAsync<JsonElement>("/api/health", Token);
        Assert.Equal("ok", health.GetProperty("status").GetString());
        var order = await _client.GetFromJsonAsync<JsonElement>("/api/orders/1", Token);
        Assert.Equal(1, order.GetProperty("id").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(order.GetProperty("status").GetString()));
    }

    [Theory]
    [InlineData("/api/orders/0", 400, "validation_failed")]
    [InlineData("/fault", 500, "internal_error")]
    public async Task ErrorsContainOnlyPublicDetails(string path, int status, string code)
    {
        using var response = await _client.GetAsync(path, Token);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync(Token);
        Assert.DoesNotContain("test-private-value", body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
        Assert.Equal(status, json.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(json.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task MissingOrderKeepsNotFound()
    {
        using var response = await _client.GetAsync("/api/orders/2", Token);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(null, 401)]
    [InlineData("guest", 403)]
    [InlineData("reader", 200)]
    public async Task AuthorizationPreservesHttpSemantics(string? role, int expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/protected");
        if (role is not null)
        {
            request.Headers.Add("X-Test-Role", role);
        }

        using var response = await _client.SendAsync(request, Token);
        Assert.Equal(expected, (int)response.StatusCode);
        if (expected == 401)
        {
            Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Test");
        }
    }

#if (DirectoryConfiguration)
    [Fact]
    public async Task EmptyOrderStatusPreventsStartup()
    {
        var builder = OrdersApplication.CreateBuilder(["--Orders:DefaultStatus="]);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var invalid = OrdersApplication.Build(builder);
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => invalid.StartAsync(Token));
        Assert.Contains("Orders:DefaultStatus", error.Message);
    }

#endif
    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _app.DisposeAsync();
    }

    private static string Fail() => throw new InvalidOperationException("test-private-value");
}
