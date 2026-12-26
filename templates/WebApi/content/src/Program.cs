#if (EnableYaml)
using ZStack.Configuration.Yaml;
#endif
#if (EnableOptions)
using ZStack.Options;
#endif
#if (EnableJson)
using ZStack.Serialization.Json;
using ZStack.AspNetCore.Json;
#endif
#if (EnableSnowflake)
using ZStack.Ids;
#if (EnableSqlSugar)
using ZStack.SqlSugar;
#endif
#endif
#if (HangfireDashboard)
using Microsoft.AspNetCore.Authentication.Cookies;
using ZStack.Hangfire.AspNetCore;
#endif
#if (EnableExceptions)
using ZStack.AspNetCore.Exceptions;
#else
using ZStack.AspNetCore;
#endif
#if (EnableUnifyResult)
using ZStack.AspNetCore.UnifyResult;
#endif
#if (UseOpenApi)
using ZStack.AspNetCore.OpenApi;
#endif
#if (EnableScalar)
using ZStack.AspNetCore.Scalar;
#endif
#if (CacheMemory || CacheRedis)
using ZStack.Caching;
#endif
#if (CacheRedis)
using ZStack.Caching.Redis;
#endif
#if (UseSerilog)
using ZStack.Logging.Serilog;
#endif
#if (HangfireSerilog)
using ZStack.Hangfire.Serilog;
#endif
#if (EnableOpenTelemetry)
using System.Diagnostics;
using System.Diagnostics.Metrics;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using ZStack.OpenTelemetry;
using ZStack.OpenTelemetry.AspNetCore;
#endif
#if ((DirectoryConfiguration || EnableYaml || EnableOptions))
using ZStack.Configuration;
#endif
#if (EnableQingTui)
using ZStack.QingTui;
#if (CacheRedis)
using ZStack.QingTui.Redis;
#endif
#endif

#if (UseSerilog)
if (Console.IsOutputRedirected)
{
    Console.OutputEncoding = new System.Text.UTF8Encoding(false);
}
#endif
var builder = OrdersApplication.CreateBuilder(args);
#if (CacheRedis)
builder.Services.AddZStackRedisCache(builder.Configuration.GetConnectionString("Cache")
    ?? throw new InvalidOperationException("请提供 ConnectionStrings__Cache 和 Cache__Prefix。"),
    builder.Configuration.GetSection("Cache"));
#if (EnableQingTui)
if (builder.Configuration.GetSection("QingTuiClient").Exists())
{
    var key = builder.Configuration["QingTuiCache:Key"]
        ?? throw new InvalidOperationException("请通过 QingTuiCache__Key 提供轻推凭据加密密钥。");
    builder.Services.AddZStackQingTuiRedis(Convert.FromBase64String(key));
}
#endif
#elif (CacheMemory)
builder.Services.AddZStackMemoryCache(builder.Configuration.GetSection("Cache"));
#endif
#if (EnableOpenTelemetry)
const string sourceName = "ZStackWebApi.Example";
builder.Services.AddZStackOpenTelemetry(builder.Configuration)
    .AddZStackAspNetCoreInstrumentation()
    .WithTracing(t => t.AddSource(sourceName))
    .WithMetrics(m => m.AddMeter(sourceName));
#endif
#if (Hangfire)
builder.Services.AddBackgroundJobs(builder.Configuration);
#endif
#if (EnableSnowflake)
if (!int.TryParse(builder.Configuration["Ids:WorkerId"], out var workerId) || workerId is < 0 or > 1023)
{
    Console.Error.WriteLine("请设置唯一的 Ids__WorkerId（0 到 1023）。");
    return 1;
}
builder.Services.AddZStackIds(workerId);
#if (EnableSqlSugar)
builder.Services.AddScoped<SqlSugarLongIdGenerator>(sp =>
{
    var generator = sp.GetRequiredService<IIdGenerator>();
    return _ => generator.NextId();
});
#endif
#endif
#if (EnableSqlSugar)
try
{
    builder.Services.AddOrderDatabase(builder.Configuration);
}
catch (OrderDatabaseException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
#endif
#if (EnableEventBus)
builder.Services.AddOrderMessaging(builder.Configuration);
#endif
var app = OrdersApplication.Build(builder);
#if (CacheMemory || CacheRedis)
app.MapGet("/api/examples/cache", async (IZStackCache cache, CancellationToken cancellationToken) =>
{
    var generatedAt = await cache.GetOrCreateAsync("example:orders:generated-at",
        _ => Task.FromResult(DateTimeOffset.UtcNow), cancellationToken: cancellationToken);
    return Results.Ok(new { generatedAt });
});
#endif
#if (EnableOpenTelemetry)
using var source = new ActivitySource(sourceName);
using var meter = new Meter(sourceName);
var calls = meter.CreateCounter<long>("example.calls");
app.MapGet("/api/examples/telemetry", () =>
{
    using var activity = source.StartActivity("template.telemetry.example");
    calls.Add(1);
    return Results.Ok(new { traceId = Activity.Current?.TraceId.ToString() });
});
#endif
await app.RunAsync();
#if (EnableSqlSugar)
return 0;
#endif

public static class OrdersApplication
{
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(OrdersApplication).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory
        });

#if ((DirectoryConfiguration || EnableYaml || EnableOptions))
#if (EnableYaml)
        builder.AddZStackDirectoryDefaultsWithYaml();
#else
        builder.AddZStackDirectoryDefaults();
#endif
#if (EnableOptions)
        builder.Services.AddZStackOptions<OrderOptions>("Orders");
#else
        builder.Services.AddOptions<OrderOptions>()
            .BindConfiguration("Orders")
            .Validate(options => !string.IsNullOrWhiteSpace(options.DefaultStatus),
                "Orders:DefaultStatus 不能为空。")
            .ValidateOnStart();
#endif
#endif
#if (EnableQingTui)
        var qingTui = builder.Configuration.GetSection("QingTuiClient");
        if (qingTui.Exists())
        {
            builder.Services.AddZStackQingTui(qingTui);
        }
#endif
#if (HangfireDashboard)
        // 接入应用自己的登录流程。只读管理页要求 JobReader 角色。
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });
        builder.Services.AddAuthorization(options => options.AddPolicy("Jobs.Read",
            policy => policy.RequireAuthenticatedUser().RequireRole("JobReader")));
        builder.Services.AddAntiforgery();
#endif
#if (HangfireSerilog)
        builder.Services.AddZStackSerilog(builder.Configuration, (sp, sinks) => sinks.ZStackHangfire(sp));
#elif (UseSerilog)
        builder.Services.AddZStackSerilog(builder.Configuration);
#endif
        builder.Services.AddControllers();
#if (UseOpenApi)
        builder.Services.AddZStackOpenApi(builder.Configuration.GetSection("OpenApi"));
#endif
#if (EnableExceptions)
        builder.Services.AddZStackExceptions();
#else
        builder.Services.AddZStackProblemDetails();
#endif
#if (EnableUnifyResult)
        builder.Services.AddZStackUnifyResult();
#endif
#if (EnableJson)
        builder.Services.AddZStackJson(json => json.UnixTimeUnit = UnixTimeUnit.Milliseconds);
#endif
        return builder;
    }

    public static WebApplication Build(WebApplicationBuilder builder)
    {
        var app = builder.Build();
        app.UseExceptionHandler();
        app.UseRouting();
#if (HangfireDashboard)
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapZStackHangfireDashboard("Jobs.Read");
#endif
        app.MapControllers();
#if (EnableJson || EnableSnowflake)
        if (app.Environment.IsDevelopment())
        {
#if (EnableJson)
            app.MapGet("/api/examples/time", () => new { now = DateTimeOffset.UtcNow });
#endif
#if (EnableSnowflake)
            app.MapPost("/api/examples/id", (IIdGenerator generator) => generator.NextId().ToString());
#endif
        }
#endif
        app.MapGet("/api/health", () => TypedResults.Ok(new { status = "ok" }));
#if (EnableSqlSugar || EnableEventBus)
        if (app.Environment.IsDevelopment())
        {
#if (EnableSqlSugar)
            app.MapGet("/api/examples/sqlsugar", (OrderDatabase database, CancellationToken token) =>
                database.ReadAsync(token));
#endif
#if (EnableEventBus)
            app.MapPost("/api/examples/eventbus", async Task<IResult> (HttpContext context) =>
            {
                var publisher = context.RequestServices.GetService<OrderPublisher>();
                if (publisher is null)
                {
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }

                var orderId = await publisher.PublishAsync(context.RequestAborted);
                return Results.Accepted(value: new OrderSubmitted(orderId));
            }).Produces<OrderSubmitted>(StatusCodes.Status202Accepted)
              .Produces(StatusCodes.Status503ServiceUnavailable);
#endif
        }
#endif
#if (UseOpenApi)
        app.MapZStackOpenApi();
#endif
#if (EnableScalar)
        app.MapZStackScalar();
#endif
        return app;
    }
}
#if ((DirectoryConfiguration || EnableYaml || EnableOptions))

public sealed class OrderOptions
{
#if (EnableOptions)
    [System.ComponentModel.DataAnnotations.Required]
#endif
    public string DefaultStatus { get; set; } = string.Empty;
}
#endif
