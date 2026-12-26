using System.Text.Json;

namespace ZStack.Exceptions.Tests;

public sealed class HttpContractTests(ExceptionHost host) : IClassFixture<ExceptionHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/error/missing", 404, "Not Found", 10001, "订单不存在")]
    [InlineData("/error/default", 400, "Bad Request", 503, "订单已关闭")]
    [InlineData("/error/custom", 471, "Client Error", 10003, "订购数超限")]
    [InlineData("/orders/cancel", 409, "Conflict", 10002, "订单状态冲突")]
    [InlineData("/error/bah", 400, "Bad Request", 400, null)]
    [InlineData("/error/legacy", 422, "Unprocessable Entity", 422, null)]
    [InlineData("/error/constructor", 403, "Forbidden", 403, null)]
    public async Task ClientErrorsExposeOnlyTheDeclaredPublicMessage(
        string path, int status, string title, int code, string? message)
    {
        var body = await ReadProblemAsync(path, status);
        Assert.Equal(title, body.GetProperty("title").GetString());
        Assert.Equal(code, body.GetProperty("code").GetInt32());
        if (message is null)
        {
            Assert.False(body.TryGetProperty("detail", out _));
        }
        else
        {
            Assert.Equal(message, body.GetProperty("detail").GetString());
        }
    }

    [Theory]
    [InlineData("/error/oh", 500, "internal_error")]
    [InlineData("/error/upstream", 500, "internal_error")]
    [InlineData("/error/server", 500, "internal_error")]
    [InlineData("/error/wrapped", 500, "internal_error")]
    [InlineData("/error/unknown", 500, "internal_error")]
    [InlineData("/orders/validate?id=invalid", 400, "validation_failed")]
    public async Task OtherErrorsKeepTheBaseWebPolicy(string path, int status, string code)
    {
        var body = await ReadProblemAsync(path, status);
        Assert.Equal(code, body.GetProperty("code").GetString());
        Assert.False(body.TryGetProperty("detail", out _));
        Assert.Equal(status == 500 ? "Internal Server Error" : "Bad Request", body.GetProperty("title").GetString());
    }

    [Theory]
    [InlineData("/error/missing", 404)]
    [InlineData("/error/bah", 400)]
    [InlineData("/error/oh", 500)]
    public async Task UnacceptableFormatKeepsStatusAndEmptyBody(string path, int status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.ParseAdd("text/plain");
        using var response = await host.Client.SendAsync(request, Token);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
    }

    private async Task<JsonElement> ReadProblemAsync(string path, int status)
    {
        using var response = await host.Client.GetAsync(path, Token);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.DoesNotContain(ExceptionHost.Secret, text);
        Assert.NotEmpty(host.Logs);
        Assert.DoesNotContain(host.Logs, entry => entry.Contains(ExceptionHost.Secret));

        var body = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal("about:blank", body.GetProperty("type").GetString());
        Assert.Equal(status, body.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("traceId").GetString()));
        Assert.All(body.EnumerateObject(), property =>
            Assert.Contains(property.Name, new[] { "type", "title", "status", "code", "traceId", "detail" }));
        return body;
    }
}
