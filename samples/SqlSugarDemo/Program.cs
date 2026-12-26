using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SqlSugar;
using ZStack.SqlSugar;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    DisableDefaults = true,
    ContentRootPath = AppContext.BaseDirectory
});
// 演示程序只加载随程序发布的内存库配置，避免误连环境变量中指定的业务库。
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
builder.Services.AddZStackSqlSugar(builder.Configuration.GetRequiredSection("DbConnection"));

using var host = builder.Build();
await host.StartAsync();
try
{
    await using var scope = host.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

    // 用只读的演示数据运行一轮分页查询，不要求预先建表。
    var page = await db.SqlQueryable<Order>("""
        SELECT 1 AS Id, 'pending' AS Status
        UNION ALL SELECT 2, 'paid'
        UNION ALL SELECT 3, 'shipped'
        """)
        .OrderBy(row => row.Id)
        .ToPagedListAsync(2, 2);
    var order = page.Items.Single();
    Console.WriteLine($"Main | page={page.Page}/{page.TotalPages} total={page.Total} order={order.Id} status={order.Status}");
}
finally
{
    await host.StopAsync();
}

public sealed class Order
{
    public int Id { get; set; }
    public string Status { get; set; } = "";
}
