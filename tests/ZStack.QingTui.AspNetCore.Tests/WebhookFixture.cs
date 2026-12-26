using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ZStack.QingTui.AspNetCore.Tests;

internal static class WebhookFixture
{
    internal static CancellationToken Token => TestContext.Current.CancellationToken;
    internal const string AppId = "orders";
    internal const string Domain = "test-domain";
    internal const string Secret = "fake-callback-token";
    internal const string EventPath = "/orders/assistant";
    internal const string MessagePath = "/orders/inbox";
    internal const string Challenge = """{  "CHALLENGE" : "a + / 中文"  }""";
    internal const string Message = """
        {"domain_id":"test-domain","appid":"orders","msg_type":"text","openid":"open","content":"测试",
         "time":"1760010000","id":21}
        """;
    internal const string Event = """
        {"domain_id":"test-domain","app_id":"orders","type":"event_callback","event_id":"21","event_time":1760010000,
         "event":{"type":"app_mention","text":"测试","open_id":"open","account_id":45,"channel_id":"qa","chat_type":"group"}}
        """;

    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    internal static WebApplication Build(Action<IServiceCollection>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthentication>("Test", null);
        builder.Services.AddAuthorization(options =>
            options.AddPolicy("TrustedProxy", policy => policy.RequireAuthenticatedUser().RequireClaim("access", "grant")));
        configure?.Invoke(builder.Services);
        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        return app;
    }

    internal sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("Test-Access", out var access))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }
            var identity = new ClaimsIdentity([new Claim("access", access.ToString())], Scheme.Name);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    internal static async Task<HttpClient> StartAsync(WebApplication app)
    {
        await app.StartAsync(Token);
        return new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(app.Urls.Single())
        };
    }

    internal static QingTuiMessageCallbackOptions MessageOptions(IQingTuiMessageCodec? codec = null,
        string appId = AppId, string? domain = Domain, int max = 8192) => new()
        {
            AppId = appId,
            DomainId = domain,
            VerificationToken = Secret,
            Codec = codec ?? new QingTuiAesCbcMessageCodec(Convert.ToBase64String(Key)),
            MaxRequestBytes = max
        };

    internal static QingTuiEventCallbackOptions EventOptions(int milliseconds = 4000) => new()
    {
        AppId = AppId,
        DomainId = Domain,
        AuthorizationPolicy = "TrustedProxy",
        ProcessingTimeout = TimeSpan.FromMilliseconds(milliseconds)
    };

    internal static Task Done<T>(T _, IServiceProvider services, CancellationToken token) => Task.CompletedTask;

    internal static string Encrypt(string text)
    {
        using var aes = Aes.Create();
        aes.Key = Key;
        return Convert.ToBase64String([.. aes.IV, .. aes.EncryptCbc(Encoding.UTF8.GetBytes(text), aes.IV)]);
    }

    internal static string Url(string ciphertext, bool challenge = false, string token = Secret, string? time = null,
        bool base64 = false, string path = MessagePath)
    {
        var timestamp = time ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        const string nonce = "x+/= !";
        var parts = new[] { timestamp, token, ciphertext, nonce };
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(string.Join("", parts.Order(StringComparer.Ordinal))));
        var signature = base64 ? Convert.ToBase64String(hash) : Convert.ToHexStringLower(hash);
        return $"{path}?timestamp={timestamp}&nonce={Uri.EscapeDataString(nonce)}&signature={Uri.EscapeDataString(signature)}"
            + (challenge ? "&echostr=" + Uri.EscapeDataString(ciphertext) : "");
    }

    internal static async Task<HttpStatusCode> PostAsync(HttpClient client, string url, string body, bool chunked = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (chunked)
        {
            request.Headers.TransferEncodingChunked = true;
        }
        using var response = await client.SendAsync(request, Token);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        return response.StatusCode;
    }

    internal static Task<HttpStatusCode> MessageAsync(HttpClient client, string text, bool chunked = false,
        string path = MessagePath)
    {
        var encrypted = Encrypt(text);
        return PostAsync(client, Url(encrypted, path: path), encrypted, chunked);
    }
}
