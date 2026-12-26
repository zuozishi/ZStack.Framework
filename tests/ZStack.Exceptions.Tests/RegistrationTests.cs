using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ZStack.AspNetCore;
using ZStack.AspNetCore.Exceptions;

namespace ZStack.Exceptions.Tests;

public sealed class RegistrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepeatedRegistrationKeepsHostHandlersAndWritersFirst(bool baseFirst)
    {
        var builder = ExceptionHost.CreateBuilder();
        var services = builder.Services;
        services.AddSingleton<IProblemDetailsWriter, HostWriter>();
        if (baseFirst)
        {
            services.AddZStackProblemDetails();
        }

        services.AddExceptionHandler<HostHandler>();
        services.AddKeyedSingleton<IExceptionHandler, HostHandler>("audit");
        Assert.Same(services, services.AddZStackExceptions());
        var count = services.Count;
        services.AddZStackProblemDetails().AddZStackExceptions();
        Assert.Equal(count, services.Count);

        await using var app = builder.Build();
        var handlers = app.Services.GetServices<IExceptionHandler>().ToArray();
        Assert.Equal(3, handlers.Length);
        Assert.IsType<HostHandler>(handlers[0]);
        Assert.IsType<HostHandler>(app.Services.GetRequiredKeyedService<IExceptionHandler>("audit"));

        app.UseExceptionHandler();
        app.MapGet("/error/{code:int}", Fail);
        using var client = await ExceptionHost.ConnectAsync(app);
        using var handled = await client.GetAsync("/error/10001", Token);
        Assert.Equal(HttpStatusCode.Conflict, handled.StatusCode);
        Assert.Empty(await handled.Content.ReadAsByteArrayAsync(Token));

        using var written = await client.GetAsync("/error/10002", Token);
        Assert.Equal(HttpStatusCode.NotFound, written.StatusCode);
        Assert.Equal("host-10002", await written.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task HostsChooseBusinessHandlingIndependently()
    {
        var first = ExceptionHost.CreateBuilder();
        first.Services.AddZStackExceptions();
        await using var enabled = first.Build();
        enabled.UseExceptionHandler();
        enabled.MapGet("/error/{code:int}", Fail);

        var second = ExceptionHost.CreateBuilder();
        second.Services.AddZStackProblemDetails();
        await using var disabled = second.Build();
        disabled.UseExceptionHandler();
        disabled.MapGet("/error/{code:int}", Fail);

        using var client = await ExceptionHost.ConnectAsync(enabled);
        using var other = await ExceptionHost.ConnectAsync(disabled);
        using var business = await client.GetAsync("/error/10001", Token);
        using var fallback = await other.GetAsync("/error/10001", Token);
        Assert.Equal(HttpStatusCode.NotFound, business.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, fallback.StatusCode);
        var text = await fallback.Content.ReadAsStringAsync(Token);
        Assert.DoesNotContain("order-missing", text);
        Assert.Equal("internal_error", JsonSerializer.Deserialize<JsonElement>(text).GetProperty("code").GetString());
    }

    private static string Fail(int code) => throw Oops.Business(code, "order-missing", 404);

    private sealed class HostHandler : IExceptionHandler
    {
        public ValueTask<bool> TryHandleAsync(HttpContext context, Exception error, CancellationToken token)
        {
            if (error is not AppException { ErrorCode: 10001 })
            {
                return ValueTask.FromResult(false);
            }

            context.Response.StatusCode = StatusCodes.Status409Conflict;
            return ValueTask.FromResult(true);
        }
    }

    private sealed class HostWriter : IProblemDetailsWriter
    {
        public bool CanWrite(ProblemDetailsContext context) => context.ProblemDetails is BusinessProblemDetails;

        public ValueTask WriteAsync(ProblemDetailsContext context) =>
            new(context.HttpContext.Response.WriteAsync($"host-{context.ProblemDetails.Extensions["code"]}",
                context.HttpContext.RequestAborted));
    }
}
