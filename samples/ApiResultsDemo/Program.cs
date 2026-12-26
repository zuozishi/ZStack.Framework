using ZStack.AspNetCore.Exceptions;
using ZStack.AspNetCore.OpenApi;
using ZStack.AspNetCore.Scalar;
using ZStack.AspNetCore.UnifyResult;
using ZStack.Exceptions;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddZStackExceptions();
builder.Services.AddZStackUnifyResult();
builder.Services.AddZStackOpenApi(builder.Configuration.GetSection("OpenApi"));

var app = builder.Build();
app.UseExceptionHandler();
app.UseRouting();
app.MapControllers();
app.MapGet("/api/health", () => new { status = "ok" });
app.MapGet("/api/inventory/{id:int}", (int id) =>
    id == 1 ? new Stock(id, 12) : throw Oops.Business(20001, "商品不存在", StatusCodes.Status404NotFound))
    .WithSummary("查询库存")
    .ProducesProblem(StatusCodes.Status404NotFound)
    .WithZStackUnifyResult();

app.MapZStackOpenApi();
app.MapZStackScalar();
await app.RunAsync();

internal sealed record Stock(int Id, int Available);
