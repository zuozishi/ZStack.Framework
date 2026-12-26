using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Hangfire;
using Hangfire.InMemory;
using Hangfire.Server;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ZStack.Hangfire.AspNetCore.Tests;

public sealed class DashboardTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Client_registration_does_not_expose_routes()
    {
        await using var app = Build();
        await app.StartAsync(Token);
        using var client = Connect(app);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/hangfire/", Token)).StatusCode);
    }

    [Fact]
    public async Task Policy_protects_pages_and_resources_on_the_configured_path()
    {
        await using var app = Build();
        app.MapZStackHangfireDashboard("operator", "/ops/jobs");
        await app.StartAsync(Token);
        using var client = Connect(app);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/hangfire/", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/ops/jobs/", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/ops/jobs/recurring", Token)).StatusCode);
        client.DefaultRequestHeaders.Add("Test-Role", "viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/ops/jobs/", Token)).StatusCode);
        client.DefaultRequestHeaders.Remove("Test-Role");
        client.DefaultRequestHeaders.Add("Test-Role", "operator");
        var home = await client.GetStringAsync("/ops/jobs/", Token);
        Assert.Contains("/ops/jobs/recurring", home);
        var recurring = await client.GetStringAsync("/ops/jobs/recurring", Token);
        Assert.DoesNotContain("/recurring/trigger", recurring);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/ops/jobs/unknown", Token)).StatusCode);
    }

    [Fact]
    public async Task Write_mode_still_rejects_requests_without_an_antiforgery_token()
    {
        await using var app = Build();
        app.MapZStackHangfireDashboard("operator", readOnly: false);
        await app.StartAsync(Token);
        using var client = Connect(app);
        client.DefaultRequestHeaders.Add("Test-Role", "operator");
        using var data = new FormUrlEncodedContent(new Dictionary<string, string> { ["jobs[]"] = "probe" });
        using var response = await client.PostAsync("/hangfire/recurring/trigger", data, Token);
        Assert.InRange((int)response.StatusCode, 400, 403);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_valid_token_allows_a_trigger_only_with_explicit_write_access(bool readOnly)
    {
        await using var app = Build();
        app.MapZStackHangfireDashboard("operator", readOnly: readOnly);
        app.MapGet("/token", (HttpContext context, IAntiforgery antiforgery) =>
            antiforgery.GetAndStoreTokens(context).RequestToken).RequireAuthorization("operator");
        await app.StartAsync(Token);
        using var client = Connect(app);
        client.DefaultRequestHeaders.Add("Test-Role", "operator");
        var token = await client.GetStringAsync("/token", Token);
        client.DefaultRequestHeaders.Add("RequestVerificationToken", token);
        using var data = new FormUrlEncodedContent(new Dictionary<string, string> { ["jobs[]"] = "probe" });
        using var response = await client.PostAsync("/hangfire/recurring/trigger", data, Token);
        var storage = app.Services.GetRequiredService<JobStorage>();
        if (readOnly)
        {
            Assert.False(response.IsSuccessStatusCode);
            Assert.Equal(0, storage.GetMonitoringApi().EnqueuedCount("default"));
        }
        else
        {
            Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
            Assert.Equal(1, storage.GetMonitoringApi().EnqueuedCount("default"));
        }
    }

    public sealed class Probe : IHangfireJob
    {
        public Task RunAsync(PerformContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public async Task Anonymous_metadata_cannot_bypass_the_policy()
    {
        await using var app = Build();
        app.MapZStackHangfireDashboard("operator").AllowAnonymous();
        await app.StartAsync(Token);
        using var client = Connect(app);
        client.DefaultRequestHeaders.Add("Test-Role", "viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/hangfire/", Token)).StatusCode);
    }

    [Fact]
    public async Task Requires_a_policy_and_a_literal_non_root_path()
    {
        await using var app = Build();
        Assert.Throws<ArgumentException>(() => app.MapZStackHangfireDashboard(" "));
        foreach (var path in new[] { "/", "jobs", "/ops/{*x}", "/jobs/", "/ops//jobs", "/../jobs" })
        {
            Assert.Throws<ArgumentException>(() => app.MapZStackHangfireDashboard("operator", path));
        }
    }

    private static WebApplication Build()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAntiforgery();
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthentication>("Test", null);
        builder.Services.AddAuthorization(options =>
            options.AddPolicy("operator", policy => policy.RequireRole("operator")));
        builder.Services.AddZStackHangfire(_ => new InMemoryStorage())
            .AddZStackRecurringJob<Probe>("probe", "0 0 1 1 *", TimeZoneInfo.Utc);
        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        return app;
    }

    private static HttpClient Connect(WebApplication app) =>
        new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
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
