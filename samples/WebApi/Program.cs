using ZStack.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddZStackProblemDetails();

var app = builder.Build();
app.UseExceptionHandler();
app.UseRouting();
app.MapControllers();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
await app.RunAsync();
