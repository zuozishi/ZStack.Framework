using Microsoft.AspNetCore.Http.HttpResults;
using ZStack.AspNetCore.OpenApi;
using ZStack.AspNetCore.Scalar;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddZStackOpenApi(builder.Configuration.GetSection("OpenApi"));

var app = builder.Build();
if (app.Configuration["PathBase"] is { Length: > 0 } pathBase)
{
    app.UsePathBase(pathBase);
    app.UseRouting();
}

app.MapGet("/api/health", () => new Health("ok"))
    .WithName("GetHealth")
    .WithTags("运行状态")
    .WithSummary("检查服务状态");

var orders = app.MapGroup("/api/orders").WithGroupName("orders").WithTags("订单");
orders.MapGet("/{id:int}", Results<Ok<Order>, NotFound> (int id) =>
    id == 1 ? TypedResults.Ok(new Order(id, "pending")) : TypedResults.NotFound())
    .WithName("GetOrder")
    .WithSummary("按编号查询订单")
    .WithDescription("输入 1 查看示例订单。其他编号返回 404。");

app.MapZStackOpenApi();
app.MapZStackScalar();
await app.RunAsync();

internal sealed record Health(string Status);
internal sealed record Order(int Id, string Status);
