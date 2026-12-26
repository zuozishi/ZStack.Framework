using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ZStack.AspNetCore.OpenApi;

namespace ZStack.AspNetCore.UnifyResult.Tests;

public sealed class RegistrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Minimal_host_can_enable_the_filter_before_problem_details_without_controllers()
    {
        await using var app = Build();
        app.UseExceptionHandler();
        app.MapZStackOpenApi();
        app.MapGet("/order", () => new Order(7)).WithZStackUnifyResult().WithZStackUnifyResult();
        app.MapGet("/failure", Order () => throw new InvalidOperationException(OrdersController.Sentinel))
            .WithZStackUnifyResult();
        await app.StartAsync(Token);
        using var client = UnifyHost.Connect(app);
        var order = JsonElement.Parse(await client.GetStringAsync("/order", Token));
        Assert.Equal(7, order.GetProperty("result").GetProperty("id").GetInt32());
        using var response = await client.GetAsync("/failure", Token);
        Assert.Equal(500, (int)response.StatusCode);
        var body = JsonElement.Parse(await response.Content.ReadAsStringAsync(Token));
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.DoesNotContain(OrdersController.Sentinel, body.GetRawText());

        var doc = await client.GetStringAsync("/openapi/default.json", Token);
        Assert.Contains("RESTfulResult", doc);
        var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>().Single(e => e.RoutePattern.RawText == "/order");
        Assert.Single(endpoint.Metadata.GetOrderedMetadata<UnifyResultAttribute>());
    }

    [Fact]
    public async Task Conflicting_route_providers_are_rejected_during_endpoint_construction()
    {
        await using var app = Build();
        app.MapGet("/order", () => new Order(7)).WithZStackUnifyResult().WithZStackUnifyResult("short");
        var sources = ((IEndpointRouteBuilder)app).DataSources;
        Assert.Throws<InvalidOperationException>(() => sources.SelectMany(s => s.Endpoints).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Never_writes_errors_after_the_response_started_or_the_client_disconnected(bool started)
    {
        await using var app = Build();
        await using var scope = app.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new UnifyResultAttribute()), "marked"));
        if (started)
        {
            http.Features.Set<IHttpResponseFeature>(new StartedResponse());
        }
        else
        {
            http.RequestAborted = new CancellationToken(canceled: true);
        }
        http.Response.StatusCode = 202;
        http.Response.Body = new MemoryStream();
        var problems = scope.ServiceProvider.GetRequiredService<IProblemDetailsService>();
        await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new ProblemDetails { Status = 500, Extensions = { ["code"] = "internal_error" } }
        });
        Assert.Equal(202, http.Response.StatusCode);
        Assert.Null(http.Response.ContentType);
        Assert.Equal(0, http.Response.Body.Length);
    }

    private static WebApplication Build()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddZStackUnifyResult().AddZStackProblemDetails().AddZStackOpenApi();
        return builder.Build();
    }

    private sealed class StartedResponse : HttpResponseFeature, IHttpResponseFeature
    {
        bool IHttpResponseFeature.HasStarted => true;
    }
}
