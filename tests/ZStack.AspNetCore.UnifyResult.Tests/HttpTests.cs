using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.AspNetCore.UnifyResult.Tests;

public sealed class HttpTests(UnifyHost host) : IClassFixture<UnifyHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/orders/7", 200)]
    [InlineData("/orders/created", 201)]
    [InlineData("/orders/accepted", 202)]
    [InlineData("/native/marked", 200)]
    [InlineData("/minimal", 200)]
    [InlineData("/minimal/typed", 200)]
    [InlineData("/minimal/duplicate", 200)]
    [InlineData("/minimal/multiple", 200)]
    [InlineData("/minimal/created", 201)]
    [InlineData("/minimal/created-route", 201)]
    [InlineData("/minimal/accepted-route", 202)]
    [InlineData("/minimal/accepted", 202)]
    [InlineData("/minimal/json", 202)]
    public async Task Wraps_explicit_success_and_keeps_status_and_location(string path, int status)
    {
        using var response = await host.Client.GetAsync(path, Token);
        var body = await ReadResult(response, status);
        Assert.Equal(7, body.GetProperty("result").GetProperty("id").GetInt32());
        Assert.Equal("success", body.GetProperty("message").GetString());
        if (status is 201 or 202 && !path.EndsWith("json", StringComparison.Ordinal))
        {
            Assert.EndsWith("/orders/7", response.Headers.Location?.OriginalString);
        }
    }

    [Theory]
    [InlineData("/orders/bad", 400)]
    [InlineData("/orders/bad-model", 400)]
    [InlineData("/orders/validate?id=123", 400)]
    [InlineData("/minimal/validate", 400)]
    [InlineData("/minimal/bad", 400)]
    [InlineData("/orders/missing", 404)]
    [InlineData("/orders/throw", 500)]
    [InlineData("/minimal/throw", 500)]
    public async Task Errors_are_sanitized_and_keep_their_HTTP_status(string path, int status)
    {
        using var response = await host.Client.GetAsync(path, Token);
        var body = await ReadResult(response, status);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("result").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("extras").ValueKind);
        Assert.DoesNotContain(OrdersController.Sentinel, body.GetRawText());
        Assert.DoesNotContain("Exception", body.GetRawText());
    }

    [Fact]
    public async Task Only_explicit_business_problems_publish_a_message()
    {
        using var response = await host.Client.GetAsync("/minimal/problem/business", Token);
        var body = await ReadResult(response, 404, 10001);
        Assert.Equal("Order not found", body.GetProperty("message").GetString());

        using var other = await host.Client.GetAsync("/minimal/problem/other", Token);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal("application/problem+json", other.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Opted_out_errors_still_use_problem_details()
    {
        using var response = await host.Client.GetAsync("/orders/native-error", Token);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var json = JsonElement.Parse(await response.Content.ReadAsStringAsync(Token));
        Assert.Equal("internal_error", json.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("/orders/native-error", "text/plain", 500)]
    [InlineData("/orders/throw", "text/plain", 500)]
    [InlineData("/minimal/throw", "application/json;q=0,*/*;q=1", 500)]
    [InlineData("/orders/validate?id=123", "text/plain", 400)]
    [InlineData("/minimal/validate", "application/*;q=0,*/*;q=1", 400)]
    public async Task Unsupported_accept_keeps_empty_failure(string path, string accept, int status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.ParseAdd(accept);
        using var response = await host.Client.SendAsync(request, Token);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
    }

    [Theory]
    [InlineData("/native", 200, """{"id":7}""")]
    [InlineData("/excluded", 200, """{"id":7}""")]
    [InlineData("/orders/raw", 200, """{"id":7}""")]
    [InlineData("/minimal/raw", 200, """{"id":7}""")]
    [InlineData("/orders/empty", 204, "")]
    [InlineData("/minimal/empty", 204, "")]
    [InlineData("/orders/text", 200, "raw")]
    [InlineData("/orders/string", 200, "raw")]
    [InlineData("/orders/stream", 200, """[{"id":7},{"id":8}]""")]
    [InlineData("/minimal/text", 200, "raw")]
    [InlineData("/minimal/stream", 200, "firstsecond")]
    [InlineData("/minimal/string", 200, "raw")]
    [InlineData("/minimal/excluded", 200, """{"id":7}""")]
    [InlineData("/unknown", 404, "")]
    [InlineData("/minimal/binding?id=bad", 400, "")]
    public async Task Preserves_other_results(string path, int status, string expected)
    {
        using var response = await host.Client.GetAsync(path, Token);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(expected, await response.Content.ReadAsStringAsync(Token));
    }

    [Theory]
    [InlineData("/orders")]
    [InlineData("/minimal")]
    public async Task Leaves_files_and_redirects_untouched(string prefix)
    {
        using var file = await host.Client.GetAsync($"{prefix}/file", Token);
        Assert.Equal("data", await file.Content.ReadAsStringAsync(Token));
        Assert.Equal("application/octet-stream", file.Content.Headers.ContentType?.MediaType);
        Assert.Equal("orders.bin", file.Content.Headers.ContentDisposition?.FileNameStar);
        using var redirect = await host.Client.GetAsync($"{prefix}/redirect", Token);
        Assert.Equal(HttpStatusCode.Found, redirect.StatusCode);
        Assert.Equal("/orders/7", redirect.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Leaves_existing_envelopes_untouched()
    {
        var json = JsonElement.Parse(await host.Client.GetStringAsync("/orders/wrapped", Token));
        Assert.Equal(27, json.GetProperty("code").GetInt32());
        Assert.Equal(7, json.GetProperty("result").GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Concurrent_requests_have_independent_extras()
    {
        await Task.WhenAll(Enumerable.Range(1, 16).Select(async page =>
        {
            using var response = await host.Client.GetAsync($"/orders/page?page={page}", Token);
            var body = await ReadResult(response, 200);
            Assert.Equal(page, body.GetProperty("extras").GetProperty("page").GetInt32());
            Assert.Equal(18, body.GetProperty("extras").GetProperty("total").GetInt32());
        }));
        using var another = await host.Client.GetAsync("/orders/7", Token);
        Assert.Equal(JsonValueKind.Null, (await ReadResult(another, 200)).GetProperty("extras").ValueKind);
    }

    [Theory]
    [InlineData("object")]
    [InlineData("json")]
    public async Task Shared_MVC_results_do_not_retain_another_requests_data(string format)
    {
        var shared = host.Services.GetRequiredService<SharedResults>();
        foreach (var page in new[] { 1, 2 })
        {
            using var response = await host.Client.GetAsync($"/orders/shared/{format}?page={page}", Token);
            var result = await ReadResult(response, 200);
            Assert.Equal(page, result.GetProperty("extras").GetInt32());
        }
        Assert.IsType<Order>(shared.Json.Value);
        Assert.IsType<Order>(shared.Object.Value);
        Assert.Equal(typeof(Order), shared.Object.DeclaredType);
        Assert.Empty(shared.Object.ContentTypes);
    }

    [Fact]
    public async Task Authentication_responses_require_explicit_adaptation()
    {
        await using var app = UnifyHost.Build(statusPages: true);
        await app.StartAsync(Token);
        using var client = UnifyHost.Connect(app);
        foreach (var (path, status) in new[] { ("/minimal/private", 401), ("/minimal/forbid", 403) })
        {
            using var original = await host.Client.GetAsync(path, Token);
            Assert.Equal(status, (int)original.StatusCode);
            Assert.Empty(await original.Content.ReadAsByteArrayAsync(Token));
            using var adapted = await client.GetAsync(path, Token);
            await ReadResult(adapted, status);
            if (status == 401)
            {
                Assert.Contains(adapted.Headers.WwwAuthenticate, item => item.Scheme == "Test");
            }
        }

        using var raw = await client.GetAsync("/minimal/native-private", Token);
        Assert.Empty(await raw.Content.ReadAsByteArrayAsync(Token));
        using var existing = await client.GetAsync("/minimal/challenge", Token);
        Assert.Equal("""{"info":"present"}""", await existing.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task Providers_are_scoped_and_isolated_by_host()
    {
        await using var other = UnifyHost.Build(name: "second", useProblems: false);
        await other.StartAsync(Token);
        using var client = UnifyHost.Connect(other);
        var first = JsonElement.Parse(await host.Client.GetStringAsync("/orders/named", Token));
        Assert.Equal("first", first.GetProperty("host").GetString());
        var second = JsonElement.Parse(await client.GetStringAsync("/minimal/named", Token));
        Assert.Equal("second", second.GetProperty("host").GetString());
        Assert.Equal(second.GetProperty("stamp").GetInt32(), second.GetProperty("data").GetProperty("id").GetInt32());
        using var response = await client.GetAsync("/orders/validate?id=123", Token);
        var error = await ReadResult(response, 400);
        Assert.DoesNotContain(OrdersController.Sentinel, error.GetRawText());
    }

    [Fact]
    public void Registration_is_repeatable_and_rejects_conflicting_named_models()
    {
        var services = new ServiceCollection();
        services.AddZStackUnifyResult().AddZStackUnifyResultProvider<ShortProvider>("short", typeof(ShortResult<>));
        var count = services.Count;
        services.AddZStackUnifyResult().AddZStackUnifyResultProvider<ShortProvider>("short", typeof(ShortResult<>));
        Assert.Equal(count, services.Count);
        Assert.Throws<InvalidOperationException>(() =>
            services.AddZStackUnifyResultProvider<ShortProvider>("short", typeof(RESTfulResult<>)));
        Assert.Throws<ArgumentException>(() =>
            services.AddZStackUnifyResultProvider<ShortProvider>("pair", typeof(KeyValuePair<,>)));
    }

    private static async Task<JsonElement> ReadResult(HttpResponseMessage response, int status, int? code = null)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var json = JsonElement.Parse(await response.Content.ReadAsStringAsync(Token));
        Assert.Equal(["code", "extras", "message", "result", "success", "traceId"],
            json.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(code ?? status, json.GetProperty("code").GetInt32());
        Assert.Equal(status < 300, json.GetProperty("success").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("traceId").GetString()));
        return json;
    }
}
