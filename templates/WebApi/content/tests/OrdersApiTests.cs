#if (Hangfire)
using Hangfire;
using Hangfire.Storage;
#if (PersistentStorage)
using Hangfire.InMemory;
using ZStack.Hangfire;
#endif
#endif
#if (CacheRedis)
using ZStack.Caching;
#endif
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
#if (UseInfrastructure)
using Microsoft.Extensions.Configuration;
#endif
using Microsoft.Extensions.DependencyInjection;
#if (EnableDirectory)
using Microsoft.Extensions.Options;
#endif
using Xunit;
#if (EnableSqlSugar)
using ZStack.SqlSugar;
#endif
#if (EnableQingTui)
using ZStack.QingTui;
#endif

public sealed class OrdersApiTests : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly WebApplication _app;
    private HttpClient _client = null!;

    private static WebApplicationBuilder CreateTestBuilder(params string[] args)
    {
        string[] startup = ["--environment=Development", .. args];
#if (UseInfrastructure)
        // 独立配置不读取部署凭据、队列连接和遥测导出端点。
        var settings = new ConfigurationBuilder().AddInMemoryCollection().Build();
#if (EnableSnowflake)
        settings["Ids:WorkerId"] = "7";
#endif
#if (EnableQingTui)
        settings["QingTuiClient:Clients:0:AppId"] = "offline-test";
        settings["QingTuiClient:Clients:0:Secret"] = "test-only";
#endif
#if (SqlSugarServer)
#if (SqlSugarProvider == "oracle")
        settings["ConnectionStrings:Orders"] = "Data Source=127.0.0.1";
#else
        settings["ConnectionStrings:Orders"] = "Server=127.0.0.1";
#endif
#endif
#if (Hangfire)
        settings["Hangfire:Server:WorkerCount"] = "1";
#endif
#if (OverrideStorage)
        var builder = OrdersApplication.CreateBuilder(startup, settings, services =>
        {
#if (CacheRedis)
            services.AddZStackMemoryCache();
#endif
#if (PersistentStorage)
            services.AddZStackHangfire(_ => new InMemoryStorage()).AddHeartbeat();
#endif
        });
#else
        var builder = OrdersApplication.CreateBuilder(startup, settings);
#endif
#else
        var builder = OrdersApplication.CreateBuilder(startup);
#endif
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        return builder;
    }

    public OrdersApiTests()
    {
        var builder = CreateTestBuilder();
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthentication>("Test", null);
        builder.Services.AddAuthorization();

        _app = OrdersApplication.Build(builder);
#if (!HangfireDashboard)
        _app.UseAuthentication();
        _app.UseAuthorization();
#endif
        _app.MapGet("/protected", () => "ok").RequireAuthorization(policy => policy.RequireRole("reader"));
        _app.MapGet("/fault", Fail);
    }

#if (EnableSnowflake)
    [Fact]
    public async Task GeneratesPositiveId()
    {
        using var response = await _client.PostAsync("/api/examples/id", null, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(long.Parse(await response.Content.ReadAsStringAsync(Token)) > 0);
    }

#endif
#if (CacheMemory || CacheRedis)
    [Fact]
    public async Task CacheReusesGeneratedValue()
    {
        var first = await _client.GetFromJsonAsync<JsonElement>("/api/examples/cache", Token);
        var second = await _client.GetFromJsonAsync<JsonElement>("/api/examples/cache", Token);
        Assert.Equal(first.GetProperty("generatedAt").ToString(), second.GetProperty("generatedAt").ToString());
    }

#endif
#if (EnableOpenTelemetry)
    [Fact]
    public async Task TelemetryEndpointIsAvailable()
    {
        using var response = await _client.GetAsync("/api/examples/telemetry", Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

#endif
    public async ValueTask InitializeAsync()
    {
        await _app.StartAsync(Token);
        _client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(_app.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

#if (EnableSqlSugar)
    [Fact]
    public async Task OrderDatabaseIsRegistered()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var sources = scope.ServiceProvider.GetRequiredService<ISqlSugarService>();
        Assert.True(sources.Contains());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<OrderDatabase>());
#if (!SqlSugarServer)
        var result = await _client.GetFromJsonAsync<OrderDatabaseResult>("/api/examples/sqlsugar", Token);
        Assert.Equal(new OrderDatabaseResult("Sqlite", 1), result);
#endif
    }

#endif
#if (EnableEventBus)
    [Fact]
    public async Task EventBusRequiresConfiguration()
    {
        Assert.Null(_app.Services.GetService<OrderPublisher>());
        using var response = await _client.PostAsync("/api/examples/eventbus", null, Token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

#endif
#if (Hangfire)
    [Fact]
    public async Task HeartbeatRunsInIsolatedStorage()
    {
        var manager = _app.Services.GetRequiredService<IRecurringJobManagerV2>();
        using var connection = manager.Storage.GetConnection();
        Assert.Equal(BackgroundJobs.HeartbeatId, Assert.Single(connection.GetRecurringJobs()).Id);
        var id = manager.TriggerJob(BackgroundJobs.HeartbeatId);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (connection.GetStateData(id)?.Name != "Succeeded")
        {
            await Task.Delay(50, timeout.Token);
        }
    }

#endif
#if (HangfireDashboard)
    [Theory]
    [InlineData(null, 401)]
    [InlineData("reader", 403)]
    [InlineData("JobReader", 200)]
    public async Task OnlyJobReadersSeeRecurringJobs(string? role, int expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/hangfire/recurring");
        if (role is not null)
        {
            request.Headers.Add("X-Test-Role", role);
        }
        using var response = await _client.SendAsync(request, Token);
        Assert.Equal(expected, (int)response.StatusCode);
        if (expected == 200)
        {
            var html = await response.Content.ReadAsStringAsync(Token);
            Assert.Contains(BackgroundJobs.HeartbeatId, html);
            Assert.DoesNotContain("/recurring/trigger", html);
        }
    }

#endif
#if (EnableQingTui)
    [Fact]
    public void QingTuiClientResolvesOffline()
    {
        var clients = _app.Services.GetRequiredService<IQingTuiClientService>();
        Assert.Equal("offline-test", clients.Get("offline-test").AppId);
    }

#endif
#if (UseOpenApi)
    [Fact]
    public async Task DevelopmentDocumentsTheOrderEndpoint()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/openapi/default.json", Token);
        var paths = document.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/orders/{id}", out _));
        using var page = await _client.GetAsync("/scalar/", Token);
#if (EnableScalar)
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
#else
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
#endif
    }

#endif
    [Fact]
    public async Task HealthAndOrderAreAvailable()
    {
        var health = await _client.GetFromJsonAsync<JsonElement>("/api/health", Token);
        Assert.Equal("ok", health.GetProperty("status").GetString());
        var order = await _client.GetFromJsonAsync<JsonElement>("/api/orders/1", Token);
#if (EnableUnifyResult)
        Assert.True(order.GetProperty("success").GetBoolean());
        Assert.Equal(200, order.GetProperty("code").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(order.GetProperty("traceId").GetString()));
        order = order.GetProperty("result");
#endif
        Assert.Equal(1, order.GetProperty("id").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(order.GetProperty("status").GetString()));
    }

#if (EnableUnifyResult)
    [Fact]
    public async Task InvalidOrderNumberKeepsBadRequest()
    {
        using var response = await _client.GetAsync("/api/orders/0", Token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.False(error.GetProperty("success").GetBoolean());
        Assert.Equal(400, error.GetProperty("code").GetInt32());
        Assert.False(string.IsNullOrEmpty(error.GetProperty("traceId").GetString()));
    }

#endif
    [Theory]
#if (!EnableUnifyResult)
    [InlineData("/api/orders/0", 400, "validation_failed")]
#endif
    [InlineData("/fault", 500, "internal_error")]
    public async Task ErrorsContainOnlyPublicDetails(string path, int status, string code)
    {
        using var response = await _client.GetAsync(path, Token);
        Assert.Equal(status, (int)response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Token);
        Assert.DoesNotContain("test-private-value", body);
        using var json = JsonDocument.Parse(body);
        Assert.False(string.IsNullOrEmpty(json.RootElement.GetProperty("traceId").GetString()));
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
        Assert.Equal(status, json.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task MissingOrderKeepsNotFound()
    {
        using var response = await _client.GetAsync("/api/orders/2", Token);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
#if (EnableExceptions || EnableUnifyResult)
        var error = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("traceId").GetString()));
#if (EnableUnifyResult)
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.False(error.GetProperty("success").GetBoolean());
#else
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(404, error.GetProperty("status").GetInt32());
#endif
#if (EnableExceptions)
        Assert.Equal(10001, error.GetProperty("code").GetInt32());
#if (EnableUnifyResult)
        Assert.Equal("Order not found", error.GetProperty("message").GetString());
#else
        Assert.Equal("Order not found", error.GetProperty("detail").GetString());
#endif
#else
        Assert.Equal(404, error.GetProperty("code").GetInt32());
#endif
#endif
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

#if (EnableDirectory)
    [Fact]
    public async Task EmptyOrderStatusPreventsStartup()
    {
        var builder = CreateTestBuilder("--Orders:DefaultStatus=");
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
