using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ZStack.Configuration;

namespace ZStack.AspNetCore.Tests;

public sealed class HostIsolationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task IndependentHostsDoNotShareConfigurationOrRequestScopes()
    {
        using var rootA = new TestDirectory();
        using var rootB = new TestDirectory();
        rootA.Write("Configuration/defaults/tenant.json", """{"Tenant":{"Name":"alpha"}}""");
        rootB.Write("Configuration/defaults/tenant.json", """{"Tenant":{"Name":"beta"}}""");
        await using var a = BuildWebApp(rootA.Path);
        await using var b = BuildWebApp(rootB.Path);

        await Task.WhenAll(a.StartAsync(Token), b.StartAsync(Token));
        using var clientA = ApiHost.Connect(a);
        using var clientB = ApiHost.Connect(b);
        var results = await Task.WhenAll(
            clientA.GetStringAsync("/scope", Token),
            clientB.GetStringAsync("/scope", Token));

        Assert.StartsWith("alpha/", results[0]);
        Assert.StartsWith("beta/", results[1]);
        var released = await a.Services.GetRequiredService<DisposalTracker>().First.Task
            .WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal($"alpha/{released}", results[0]);

        await a.StopAsync(Token);
        var next = await clientB.GetStringAsync("/scope", Token);
        Assert.StartsWith("beta/", next);
        Assert.NotEqual(results[1], next);
    }

    [Fact]
    public async Task GenericAndWebHostsBindTheSameOptions()
    {
        using var root = new TestDirectory();
        root.Write("Configuration/defaults/defaults.ini", "[Tenant]\nName=default");
        root.Write("Configuration/environments/Production/tenant.json", """{"Tenant":{"Name":"live"}}""");
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = "Production",
            ContentRootPath = root.Path,
            DisableDefaults = true
        });
        builder.AddZStackDirectoryDefaults();
        builder.Services.AddOptions<TenantOptions>().BindConfiguration("Tenant");
        using var generic = builder.Build();
        await using var web = BuildWebApp(root.Path);
        await generic.StartAsync(Token);
        await web.StartAsync(Token);

        var expected = generic.Services.GetRequiredService<IOptions<TenantOptions>>().Value.Name;
        Assert.Equal("live", expected);
        Assert.Equal(expected, web.Services.GetRequiredService<IOptions<TenantOptions>>().Value.Name);
        await generic.StopAsync(Token);
    }

    [Fact]
    public async Task RepeatedRegistrationPreservesKeyedServicesAndCustomHandlers()
    {
        var builder = ApiHost.CreateBuilder();
        var services = builder.Services;
        services.AddExceptionHandler<CustomHandler>();
        services.AddKeyedSingleton<IExceptionHandler, CustomHandler>("audit");
        services.AddZStackProblemDetails();
        services.AddControllers();
        var count = services.Count;
        services.AddZStackProblemDetails();
        Assert.Equal(count, services.Count);

        await using var app = builder.Build();
        var handlers = app.Services.GetServices<IExceptionHandler>().ToArray();
        Assert.Equal(2, handlers.Length);
        Assert.IsType<CustomHandler>(handlers[0]);
        Assert.IsType<CustomHandler>(app.Services.GetRequiredKeyedService<IExceptionHandler>("audit"));

        var mvc = app.Services.GetRequiredService<IOptions<ApiBehaviorOptions>>().Value;
        var result = mvc.InvalidModelStateResponseFactory(new ActionContext { HttpContext = new DefaultHttpContext() });
        var body = Assert.IsType<ProblemDetails>(Assert.IsType<ObjectResult>(result).Value);
        Assert.Equal("validation_failed", body.Extensions["code"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandlerRegistrationKeepsTheFallbackLast(bool registerDefaultsFirst)
    {
        var builder = ApiHost.CreateBuilder();
        var services = builder.Services;
        if (registerDefaultsFirst)
        {
            services.AddZStackProblemDetails();
        }
        services.AddExceptionHandler<CustomHandler>();
        services.AddKeyedSingleton<IExceptionHandler, ApiHost.BusinessErrorHandler>("audit");
        services.AddZStackExceptionHandler<ApiHost.BusinessErrorHandler>();
        var count = services.Count;
        services.AddZStackProblemDetails().AddZStackExceptionHandler<ApiHost.BusinessErrorHandler>();
        Assert.Equal(count, services.Count);

        await using var app = builder.Build();
        var handlers = app.Services.GetServices<IExceptionHandler>().ToArray();
        Assert.Equal(3, handlers.Length);
        Assert.IsType<CustomHandler>(handlers[0]);
        Assert.IsType<ApiHost.BusinessErrorHandler>(handlers[1]);
        Assert.NotSame(handlers[1], app.Services.GetRequiredKeyedService<IExceptionHandler>("audit"));

        app.UseExceptionHandler();
        app.MapGet("/conflict", () => Task.FromException<string>(new OrderConflictException()));
        await app.StartAsync(Token);
        using var client = ApiHost.Connect(app);
        using var response = await client.GetAsync("/conflict", Token);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task FallbackResolvesTheProblemWriterInTheRequestScope()
    {
        var builder = ApiHost.CreateBuilder();
        builder.Services.AddZStackProblemDetails();
        builder.Services.AddScoped<IProblemDetailsService, RequestProblems>();
        await using var app = builder.Build();
        app.UseExceptionHandler();
        app.MapGet("/fault", () => Task.FromException<string>(new InvalidOperationException()));
        await app.StartAsync(Token);
        using var client = ApiHost.Connect(app);
        using var first = await client.GetAsync("/fault", Token);
        using var second = await client.GetAsync("/fault", Token);
        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, first.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, second.StatusCode);
        Assert.NotEqual(await first.Content.ReadAsStringAsync(Token), await second.Content.ReadAsStringAsync(Token));
    }

    private sealed class RequestProblems : IProblemDetailsService
    {
        private readonly string _id = Guid.NewGuid().ToString("N");

        public ValueTask WriteAsync(ProblemDetailsContext context) =>
            new(context.HttpContext.Response.WriteAsync(_id, context.HttpContext.RequestAborted));
    }

    private static WebApplication BuildWebApp(string root)
    {
        var builder = ApiHost.CreateBuilder(root);
        builder.AddZStackDirectoryDefaults();
        builder.Services.AddOptions<TenantOptions>().BindConfiguration("Tenant")
            .Validate(o => !string.IsNullOrEmpty(o.Name)).ValidateOnStart();
        builder.Services.AddZStackProblemDetails();
        builder.Services.AddSingleton<DisposalTracker>();
        builder.Services.AddScoped<ScopeProbe>();
        var app = builder.Build();
        app.UseExceptionHandler();
        app.MapGet("/scope", (IOptions<TenantOptions> tenant, ScopeProbe scope) =>
            $"{tenant.Value.Name}/{scope.Id}");
        return app;
    }

    private sealed class TenantOptions
    {
        public string? Name { get; set; }
    }

    private sealed class DisposalTracker
    {
        public TaskCompletionSource<Guid> First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ScopeProbe(DisposalTracker tracker) : IAsyncDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();

        public ValueTask DisposeAsync()
        {
            tracker.First.TrySetResult(Id);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CustomHandler : IExceptionHandler
    {
        public ValueTask<bool> TryHandleAsync(
            HttpContext httpContext, Exception exception, CancellationToken cancellationToken) =>
            ValueTask.FromResult(false);
    }
}
