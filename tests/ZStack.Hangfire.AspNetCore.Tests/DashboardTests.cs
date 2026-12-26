using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Hangfire;
using Hangfire.Console.Extensions;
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
using ZStack.Hangfire.Console;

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

    [Fact]
    public async Task Progress_is_visible_on_the_authorized_read_only_dashboard_while_the_job_runs()
    {
        var state = new ProgressState();
        await using var app = Build(services =>
        {
            services.AddSingleton(state);
            services.Configure<HangfireOptions>(options => options.Server.WorkerCount = 1);
            services.AddZStackHangfireConsole().AddZStackJob<ProgressJob>().AddZStackHangfireServer();
        });
        app.MapZStackHangfireDashboard("operator", "/ops/jobs");
        app.MapGet("/token", (HttpContext context, IAntiforgery antiforgery) =>
            antiforgery.GetAndStoreTokens(context).RequestToken).RequireAuthorization("operator");
        await app.StartAsync(Token);
        using var client = Connect(app);
        var jobs = app.Services.GetRequiredService<IBackgroundJobClientV2>();
        var id = jobs.EnqueueJob<ProgressJob>()!;
        try
        {
            await state.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            var page = $"/ops/jobs/jobs/details/{id}";
            const string api = "/ops/jobs/console/progress";
            using var data = new FormUrlEncodedContent(new Dictionary<string, string> { ["jobs[]"] = id });
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(api, data, Token)).StatusCode);
            client.DefaultRequestHeaders.Add("Test-Role", "viewer");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(page, Token)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(api, data, Token)).StatusCode);
            client.DefaultRequestHeaders.Remove("Test-Role");
            client.DefaultRequestHeaders.Add("Test-Role", "operator");
            var html = await client.GetStringAsync(page, Token);
            var processing = await client.GetStringAsync("/ops/jobs/jobs/processing", Token);
            Assert.Contains($"/ops/jobs/jobs/details/{id}", processing);
            Assert.DoesNotContain("name=\"jobs[]\"", processing);
            var resource = Regex.Match(processing, @"/ops/jobs/js[0-9]+").Value;
            Assert.NotEmpty(resource);
            var script = await client.GetStringAsync(resource, Token);
            Assert.Contains("bindReadOnlyProgress", script);
            Assert.Contains("console-area", html);
            Assert.Contains("ImportBatch", html);
            Assert.Contains("data-value=\"37\"", html);
            Assert.InRange((int)(await client.PostAsync(api, data, Token)).StatusCode, 400, 403);
            client.DefaultRequestHeaders.Add("RequestVerificationToken", await client.GetStringAsync("/token", Token));
            using var result = await client.PostAsync(api, data, Token);
            result.EnsureSuccessStatusCode();
            var json = await result.Content.ReadFromJsonAsync<Dictionary<string, double>>(Token);
            Assert.Equal(37, json![id]);
        }
        finally
        {
            state.Release.TrySetResult();
        }

        using var connection = jobs.Storage.GetConnection();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (connection.GetStateData(id)?.Name != "Succeeded")
        {
            await Task.Delay(50, timeout.Token);
        }
        var final = await client.GetStringAsync($"/ops/jobs/jobs/details/{id}", Token);
        Assert.Contains("ImportBatch", final);
        Assert.Contains("data-value=\"100\"", final);
    }

    [Fact]
    public async Task Console_assets_accept_repeated_mapping_and_reject_conflicting_web_settings()
    {
        await using var app = Build(services => services.AddZStackHangfireConsole());
        app.MapZStackHangfireDashboard("operator", "/first");
        app.MapZStackHangfireDashboard("operator", "/second");
        await using var other = Build(services =>
        {
            services.AddZStackHangfireConsole();
            services.Configure<global::Hangfire.Console.ConsoleOptions>(options => options.PollInterval = 1500);
        });
        Assert.Throws<InvalidOperationException>(() => other.MapZStackHangfireDashboard("operator"));
    }

    public sealed class ProgressState
    {
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class ProgressJob(ProgressState state, IProgressBarFactory factory) : IHangfireJob
    {
        public async Task RunAsync(PerformContext context, CancellationToken cancellationToken)
        {
            var bar = factory.Create("ImportBatch");
            bar.SetValue(37);
            state.Ready.TrySetResult();
            await state.Release.Task.WaitAsync(cancellationToken);
            bar.SetValue(100);
        }
    }

    private static WebApplication Build(Action<IServiceCollection>? configure = null)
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
        configure?.Invoke(builder.Services);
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
