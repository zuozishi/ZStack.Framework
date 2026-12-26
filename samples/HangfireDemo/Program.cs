using Hangfire;
using Hangfire.InMemory;
using Hangfire.Server;
using Hangfire.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZStack.Hangfire;

const string heartbeat = "zstack-template-heartbeat";
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Services.AddZStackHangfire(_ => new InMemoryStorage(), builder.Configuration.GetSection("Hangfire"))
    .AddZStackRecurringJob<Heartbeat>(heartbeat, "*/5 * * * *",
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Hong_Kong"), "heartbeat")
    .AddZStackHangfireServer();

using var host = builder.Build();
await host.StartAsync();
try
{
    var manager = host.Services.GetRequiredService<IRecurringJobManagerV2>();
    using var connection = manager.Storage.GetConnection();
    var definition = connection.GetRecurringJobs().Single();

    // 示例直接触发一次，并等待该 ID 进入成功状态，无需等到下一个五分钟边界。
    var id = manager.TriggerJob(heartbeat);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    while (connection.GetStateData(id)?.Name != "Succeeded")
    {
        await Task.Delay(50, timeout.Token);
    }
    Console.WriteLine($"HangfireDemo | {definition.Id} {definition.Cron} | Succeeded");
}
finally
{
    await host.StopAsync();
}

public sealed class Heartbeat(ILogger<Heartbeat> logger) : IHangfireJob
{
    public Task RunAsync(PerformContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation("心跳任务 {JobId} 执行于 {Time}", context.BackgroundJob.Id, DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }
}
