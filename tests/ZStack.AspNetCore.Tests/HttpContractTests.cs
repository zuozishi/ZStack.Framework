using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.AspNetCore.Tests;

public sealed class HttpContractTests(ApiHost host) : IClassFixture<ApiHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/api/ok", 200, """{"id":1}""")]
    [InlineData("/api/empty", 204, "")]
    [InlineData("/api/bad", 400, """{"code":"order_rejected"}""")]
    [InlineData("/api/missing", 404, """{"code":"order_missing"}""")]
    [InlineData("/api/conflict", 409, "")]
    [InlineData("/number?id=invalid", 400, "")]
    [InlineData("/not-mapped", 404, "")]
    [InlineData("/stream", 200, "firstsecond")]
    public async Task PreservesResults(string path, int status, string expected)
    {
        using var response = await host.Client.GetAsync(path, Token);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(expected, await response.Content.ReadAsStringAsync(Token));
    }

    [Theory]
    [InlineData("/api/created", 201)]
    [InlineData("/api/accepted", 202)]
    [InlineData("/api/redirect", 302)]
    public async Task PreservesLocation(string path, int status)
    {
        using var response = await host.Client.GetAsync(path, Token);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("/orders/7", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task PreservesFileHeadersAndContent()
    {
        using var response = await host.Client.GetAsync("/api/file", Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("orders.bin", response.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal("data", await response.Content.ReadAsStringAsync(Token));
    }

    [Theory]
    [InlineData("/api/validate", 400, "validation_failed")]
    [InlineData("/api/error", 500, "internal_error")]
    [InlineData("/minimal-error", 500, "internal_error")]
    public async Task ErrorsAreSafeProblemDetails(string path, int status, string code)
    {
        using var response = await host.Client.GetAsync(path, Token);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.DoesNotContain(ProbeController.Sentinel, text);
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        Assert.Equal(status, root.GetProperty("status").GetInt32());
        Assert.Equal(code, root.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("traceId").GetString()));
        Assert.All(root.EnumerateObject(), property =>
            Assert.Contains(property.Name, new[] { "title", "type", "status", "traceId", "code" }));
    }

    [Fact]
    public async Task UnsupportedErrorFormatKeepsEmpty500()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/error");
        request.Headers.Accept.ParseAdd("text/plain");
        using var response = await host.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
    }

    [Fact]
    public async Task ProtectedEndpointRunsOnlyAfterSuccessfulAuthorization()
    {
        using var anonymous = await host.Client.GetAsync("/private", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Contains(anonymous.Headers.WwwAuthenticate, item => item.Scheme == "Test");
        using var denied = await SendWithRole("guest");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(0, host.Visits);
        using var allowed = await SendWithRole("reader");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(1, host.Visits);

        async Task<HttpResponseMessage> SendWithRole(string role)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/private");
            request.Headers.Add("X-Test-Role", role);
            return await host.Client.SendAsync(request, Token);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NeverRewritesStartedOrAbortedResponses(bool started)
    {
        var context = new DefaultHttpContext();
        if (started)
        {
            context.Features.Set<IHttpResponseFeature>(new StartedResponse());
        }
        else
        {
            context.RequestAborted = new CancellationToken(canceled: true);
        }

        context.Response.StatusCode = 202;
        var handler = host.Services.GetServices<IExceptionHandler>().Last();
        var result = await handler.TryHandleAsync(context, new Exception(), Token);

        Assert.False(result);
        Assert.Equal(202, context.Response.StatusCode);
    }

    [Fact]
    public async Task DiagnosticsExcludeExceptionAndModelStateValues()
    {
        var traces = new ConcurrentDictionary<string, TaskCompletionSource<string>>();
        TaskCompletionSource<string> Trace(string id) =>
            traces.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                var tags = activity.TagObjects.Concat(activity.Events.SelectMany(item => item.Tags));
                Trace(activity.Id!).TrySetResult(string.Join(",", tags));
            }
        };
        ActivitySource.AddActivityListener(listener);
        using var error = await host.Client.GetAsync("/api/error", Token);
        using var validation = await host.Client.GetAsync("/api/validate", Token);
        Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, validation.StatusCode);

        // 响应可能早于 ActivityStopped 到达。只检查这两次请求，避免其他并行测试影响结果。
        foreach (var response in new[] { error, validation })
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
            var id = json.RootElement.GetProperty("traceId").GetString()!;
            var details = await Trace(id).Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.DoesNotContain(ProbeController.Sentinel, details);
        }

        Assert.NotEmpty(host.Logs.Entries);
        Assert.DoesNotContain(host.Logs.Entries, e => e.Contains(ProbeController.Sentinel));
    }

    private sealed class StartedResponse : HttpResponseFeature, IHttpResponseFeature
    {
        bool IHttpResponseFeature.HasStarted => true;
    }
}
