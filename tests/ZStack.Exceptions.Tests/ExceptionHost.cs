using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ZStack.AspNetCore.Exceptions;

namespace ZStack.Exceptions.Tests;

public sealed class ExceptionHost : IAsyncLifetime
{
    internal const string Secret = "synthetic-private-diagnostic";

    private readonly WebApplication _app;
    internal ConcurrentQueue<string> Logs { get; } = new();
    internal HttpClient Client { get; private set; } = null!;

    public ExceptionHost()
    {
        var builder = CreateBuilder();
        builder.Logging.AddProvider(new CaptureLogs(Logs));
        builder.Services.AddControllers().AddApplicationPart(typeof(OrderController).Assembly);
        builder.Services.AddZStackExceptions();
        _app = builder.Build();
        _app.UseExceptionHandler();
        _app.MapControllers();
        _app.MapGet("/error/{kind}", Fail);
    }

    private static string Fail(string kind)
    {
        var cause = new InvalidOperationException(Secret);
        throw kind switch
        {
            "missing" => Oops.Business(10001, "订单不存在", 404, cause),
            "default" => Oops.Business(503, "订单已关闭", innerException: cause),
            "custom" => Oops.Business(10003, "订购数超限", 471),
            "bah" => Oops.Bah(Secret, cause),
            "legacy" => Oops.Throw(422, Secret, cause),
            "constructor" => new AppException(403, Secret, cause),
            "oh" => Oops.Oh(Secret, cause),
            "upstream" => Oops.Throw(10001, Secret, cause),
            "server" => Oops.Business(10002, Secret, 503, cause),
            "wrapped" => new InvalidOperationException(Secret, Oops.Business(10001, Secret, 404)),
            _ => cause
        };
    }

    internal static WebApplicationBuilder CreateBuilder()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = "Production"
        });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        return builder;
    }

    internal static async Task<HttpClient> ConnectAsync(WebApplication app)
    {
        await app.StartAsync(TestContext.Current.CancellationToken);
        return new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(app.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    public async ValueTask InitializeAsync() => Client = await ConnectAsync(_app);

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        await _app.DisposeAsync();
    }

    private sealed class CaptureLogs(ConcurrentQueue<string> entries) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            entries.Enqueue($"{formatter(state, exception)} {exception}");
    }
}

[ApiController]
[Route("orders")]
public sealed class OrderController : ControllerBase
{
    [HttpGet("cancel")]
    public IActionResult Cancel() =>
        throw Oops.Business(10002, "订单状态冲突", 409, new InvalidOperationException(ExceptionHost.Secret));

    [HttpGet("validate")]
    public IActionResult Validate([FromQuery] int id) => Ok(id);
}
