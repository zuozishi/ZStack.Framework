using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using ZStack.AspNetCore;
using ZStack.AspNetCore.Exceptions;

namespace ZStack.Exceptions.Tests;

public sealed class HandlerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SingletonWritesOnlySafeFieldsThroughTheCurrentRequestService()
    {
        await using var provider = new ServiceCollection()
            .AddScoped<IProblemDetailsService, ScopedProblems>()
            .AddZStackExceptions()
            .BuildServiceProvider(validateScopes: true);
        var handler = provider.GetServices<IExceptionHandler>().First();
        using var activity = new Activity("test-request").Start();

        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();
        await CheckAsync(first.ServiceProvider, 10001);
        await CheckAsync(second.ServiceProvider, 10002);

        async Task CheckAsync(IServiceProvider services, int code)
        {
            var context = new DefaultHttpContext { RequestServices = services };
            var error = Oops.Business(code, "public", 409, new Exception(ExceptionHost.Secret));
            error.Data["private"] = ExceptionHost.Secret;
            Assert.True(await handler.TryHandleAsync(context, error, Token));
            Assert.Equal(409, context.Response.StatusCode);

            var problems = Assert.IsType<ScopedProblems>(services.GetRequiredService<IProblemDetailsService>());
            var write = Assert.Single(problems.Writes);
            Assert.Same(context, write.HttpContext);
            Assert.Null(write.Exception);
            var details = Assert.IsType<BusinessProblemDetails>(write.ProblemDetails);
            Assert.Equal("public", details.Detail);
            Assert.Equal(2, details.Extensions.Count);
            Assert.Equal(code, details.Extensions["code"]);
            Assert.Equal(activity.Id, details.Extensions["traceId"]);
        }
    }

    [Theory]
    [InlineData("started")]
    [InlineData("aborted")]
    [InlineData("canceled")]
    [InlineData("server")]
    [InlineData("unknown")]
    public async Task IgnoredRequestsDoNotResolveServicesOrModifyStatus(string mode)
    {
        await using var provider = new ServiceCollection().AddZStackExceptions().BuildServiceProvider();
        var handler = provider.GetServices<IExceptionHandler>().First();
        var context = new DefaultHttpContext();
        var canceled = new CancellationToken(canceled: true);
        if (mode == "started")
        {
            context.Features.Set<IHttpResponseFeature>(new StartedResponse());
        }
        else if (mode == "aborted")
        {
            context.RequestAborted = canceled;
        }

        context.Response.StatusCode = 202;
        var error = mode switch
        {
            "server" => Oops.Oh(ExceptionHost.Secret),
            "unknown" => new Exception(ExceptionHost.Secret),
            _ => Oops.Business(10001, "public", 409)
        };
        var handled = await handler.TryHandleAsync(context, error, mode == "canceled" ? canceled : Token);
        Assert.False(handled);
        Assert.Equal(202, context.Response.StatusCode);
    }

    private sealed class ScopedProblems : IProblemDetailsService
    {
        public List<ProblemDetailsContext> Writes { get; } = [];

        public ValueTask WriteAsync(ProblemDetailsContext context) => throw new NotSupportedException();

        public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context)
        {
            Writes.Add(context);
            return ValueTask.FromResult(false);
        }
    }

    private sealed class StartedResponse : HttpResponseFeature, IHttpResponseFeature
    {
        bool IHttpResponseFeature.HasStarted => true;
    }
}
