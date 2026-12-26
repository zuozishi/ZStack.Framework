using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZStack.Logging.Serilog;

var builder = Host.CreateEmptyApplicationBuilder(null);
builder.Configuration.SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json");
builder.Services.AddZStackSerilog(builder.Configuration);
using var host = builder.Build();
await host.StartAsync();
var log = host.Services.GetRequiredService<ILogger<Program>>();
using (var operation = new Activity("orders.import").Start())
using (log.BeginScope(new Dictionary<string, object> { ["BatchId"] = 42 }))
{
    log.LogInformation("导入 {Count} 条订单，联系人 {CustomerEmail}", 3, "sample-private@example.invalid");
    log.LogWarning(new InvalidOperationException("sample-private-detail"), "未能刷新凭据 {AccessToken}", "sample-private-token");
}
await host.StopAsync();
