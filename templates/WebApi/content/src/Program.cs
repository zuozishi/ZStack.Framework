#if (HangfireDashboard)
using Microsoft.AspNetCore.Authentication.Cookies;
using ZStack.Hangfire.AspNetCore;
#endif
using ZStack.AspNetCore;
#if (DirectoryConfiguration)
using ZStack.Configuration;
#endif
#if (EnableQingTui)
using ZStack.QingTui;
#endif

var builder = OrdersApplication.CreateBuilder(args);
#if (Hangfire)
builder.Services.AddBackgroundJobs(builder.Configuration);
#endif
var app = OrdersApplication.Build(builder);
await app.RunAsync();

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

#if (DirectoryConfiguration)
        builder.AddZStackDirectoryDefaults();
        builder.Services.AddOptions<OrderOptions>()
            .BindConfiguration("Orders")
            .Validate(options => !string.IsNullOrWhiteSpace(options.DefaultStatus),
                "Orders:DefaultStatus 不能为空。")
            .ValidateOnStart();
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
        builder.Services.AddControllers();
        builder.Services.AddZStackProblemDetails();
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
        app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
        return app;
    }
}
#if (DirectoryConfiguration)

public sealed class OrderOptions
{
    public string DefaultStatus { get; set; } = string.Empty;
}
#endif
