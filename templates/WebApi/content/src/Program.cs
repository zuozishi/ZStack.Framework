using ZStack.AspNetCore;
#if (DirectoryConfiguration)
using ZStack.Configuration;
#endif

var builder = OrdersApplication.CreateBuilder(args);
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
        builder.Services.AddControllers();
        builder.Services.AddZStackProblemDetails();
        return builder;
    }

    public static WebApplication Build(WebApplicationBuilder builder)
    {
        var app = builder.Build();
        app.UseExceptionHandler();
        app.UseRouting();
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
