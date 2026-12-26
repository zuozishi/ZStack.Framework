using JsonDemo;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Mvc;
using ZStack.AspNetCore.Json;
using ZStack.AspNetCore.OpenApi;
using ZStack.Serialization.Json;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddZStackJson(options => options.UnixTimeUnit = UnixTimeUnit.Milliseconds);
builder.Services.AddControllers();
builder.Services.AddZStackOpenApi();
builder.Services.ConfigureAll<OpenApiOptions>(options => options.AddSchemaTransformer<TimeSchemaTransformer>());

var app = builder.Build();
app.MapPost("/minimal", (Delivery delivery) => delivery);
app.MapControllers();
app.MapZStackOpenApi();
await app.RunAsync();

public sealed record Delivery(int Id, DateTimeOffset ScheduledAt, DateTime? DeliveredAt);

[ApiController]
[Route("mvc")]
public sealed class DeliveriesController : ControllerBase
{
    [HttpPost]
    public Delivery Echo(Delivery delivery) => delivery;
}
