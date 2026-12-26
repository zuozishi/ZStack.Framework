using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZStack.AspNetCore.OpenApi;

namespace ZStack.AspNetCore.UnifyResult.Tests;

public sealed class UnifyHost : IAsyncLifetime
{
    private readonly WebApplication _app = Build();

    internal HttpClient Client { get; private set; } = null!;
    internal IServiceProvider Services => _app.Services;

    internal static WebApplication Build(string name = "first", bool statusPages = false, bool useProblems = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenApi:Environments:0"] = "Production"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var services = builder.Services;
        services.AddControllers().AddApplicationPart(typeof(OrdersController).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault);
        services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", null);
        services.AddAuthorization();
        if (useProblems)
        {
            services.AddZStackProblemDetails();
        }

        services.AddZStackUnifyResult();
        services.AddSingleton(new HostName(name));
        services.AddScoped<RequestStamp>();
        services.AddSingleton<SharedResults>();
        services.AddZStackUnifyResultProvider<ShortProvider>("short", typeof(ShortResult<>));
        services.AddZStackOpenApi(builder.Configuration.GetSection("OpenApi"));

        var app = builder.Build();
        if (useProblems)
        {
            app.UseExceptionHandler();
        }
        app.UseRouting();
        if (statusPages)
        {
            app.UseZStackUnifyResultStatusCodes();
        }
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapZStackOpenApi();

        app.MapGet("/minimal", () => new Order(7)).WithZStackUnifyResult();
        app.MapGet("/minimal/raw", () => new Order(7));
        app.MapGet("/minimal/named", (RequestStamp stamp) => new Order(stamp.Value)).WithZStackUnifyResult("short");
        app.MapGet("/minimal/duplicate", () => new Order(7)).WithZStackUnifyResult().WithZStackUnifyResult();
        app.MapGet("/minimal/excluded", () => new Order(7)).WithZStackUnifyResult().WithMetadata(new NonUnifyAttribute());
        app.MapGet("/minimal/string", () => "raw").WithZStackUnifyResult();
        app.MapGet("/minimal/typed", () => TypedResults.Ok(new Order(7))).WithZStackUnifyResult();
        app.MapGet("/minimal/multiple", Results<Ok<Order>, NotFound> () => TypedResults.Ok(new Order(7)))
            .WithZStackUnifyResult();
        app.MapGet("/minimal/created", () => TypedResults.Created("/orders/7", new Order(7))).WithZStackUnifyResult();
        app.MapGet("/minimal/created-route", () => TypedResults.CreatedAtRoute(new Order(7),
            "OrderById", new { id = 7 })).WithZStackUnifyResult();
        app.MapGet("/minimal/accepted-route", () => TypedResults.AcceptedAtRoute(new Order(7),
            "OrderById", new { id = 7 })).WithZStackUnifyResult();
        app.MapGet("/minimal/accepted", () => Results.Accepted("/orders/7", new Order(7))).WithZStackUnifyResult();
        app.MapGet("/minimal/json", () => Results.Json(new Order(7), statusCode: 202)).WithZStackUnifyResult();
        app.MapGet("/minimal/empty", () => Results.NoContent()).WithZStackUnifyResult();
        app.MapGet("/minimal/file", () => Results.File("data"u8.ToArray(), "application/octet-stream", "orders.bin"))
            .WithZStackUnifyResult();
        app.MapGet("/minimal/redirect", () => Results.Redirect("/orders/7")).WithZStackUnifyResult();
        app.MapGet("/minimal/text", () => Results.Text("raw")).WithZStackUnifyResult();
        app.MapGet("/minimal/stream", async (HttpContext http) =>
        {
            await http.Response.WriteAsync("first", http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
            await http.Response.WriteAsync("second", http.RequestAborted);
            return Results.Empty;
        }).WithZStackUnifyResult();
        app.MapGet("/minimal/throw", Order () => throw new InvalidOperationException(OrdersController.Sentinel))
            .WithZStackUnifyResult();
        app.MapGet("/minimal/bad", () => TypedResults.BadRequest(OrdersController.Sentinel)).WithZStackUnifyResult();
        app.MapGet("/minimal/validate", () => TypedResults.ValidationProblem(
            new Dictionary<string, string[]> { ["token"] = [OrdersController.Sentinel] })).WithZStackUnifyResult();
        app.MapGet("/minimal/binding", (int id) => new Order(id)).WithZStackUnifyResult();
        if (useProblems)
        {
            app.MapGet("/minimal/problem/{kind}", WriteProblem).WithZStackUnifyResult();
        }
        app.MapGet("/minimal/private", () => new Order(7)).WithZStackUnifyResult().RequireAuthorization();
        app.MapGet("/minimal/forbid", () => TypedResults.Forbid()).WithZStackUnifyResult();
        app.MapGet("/minimal/challenge", () => Results.Json(new { info = "present" }, statusCode: 401))
            .WithZStackUnifyResult();
        app.MapGet("/minimal/native-private", () => new Order(7)).RequireAuthorization();
        return app;
    }

    private static async Task<IResult> WriteProblem(HttpContext context, IProblemDetailsService service, string kind)
    {
        ProblemDetails problem = kind == "business" ? new BusinessProblemDetails() : new ProblemDetails();
        problem.Status = context.Response.StatusCode = 404;
        problem.Extensions["code"] = 10001;
        problem.Detail = "Order not found";
        await service.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
        return Results.Empty;
    }

    internal static HttpClient Connect(WebApplication app) =>
        new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(app.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(15)
        };

    public async ValueTask InitializeAsync()
    {
        await _app.StartAsync(TestContext.Current.CancellationToken);
        Client = Connect(_app);
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        await _app.DisposeAsync();
    }

    private sealed class TestAuth(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.NoResult());

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.Headers.WWWAuthenticate = Scheme.Name;
            return base.HandleChallengeAsync(properties);
        }
    }
}

internal sealed record HostName(string Value);
internal sealed record RequestStamp
{
    public int Value { get; } = Random.Shared.Next(1, int.MaxValue);
}

internal sealed record ShortResult<T>(T Data, string Host, int Stamp);

internal sealed class ShortProvider(HostName host, RequestStamp stamp) : IUnifyResultProvider
{
    public object Create(UnifyResultContext context) =>
        new ShortResult<object?>(context.Result, host.Value, stamp.Value);
}
