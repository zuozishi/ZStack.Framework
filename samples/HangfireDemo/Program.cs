using Hangfire;
using Hangfire.Common;
using Hangfire.Console;
using Hangfire.Console.Extensions;
using Hangfire.Console.Monitoring;
using Hangfire.InMemory;
using Hangfire.Server;
using Hangfire.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZStack.Hangfire;
using ZStack.Hangfire.Console;

const string heartbeat = "zstack-template-heartbeat";
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Services.AddZStackHangfire(_ => new InMemoryStorage(), builder.Configuration.GetSection("Hangfire"))
    .AddZStackHangfireConsole()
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
    var processing = manager.Storage.GetMonitoringApi().JobDetails(id).History.First(s => s.StateName == "Processing");
    var startedAt = JobHelper.DeserializeDateTime(processing.Data["StartedAt"]);
    var progress = manager.Storage.GetConsoleApi().GetLines(id, startedAt, LineType.ProgressBar)
        .OfType<ProgressBarDto>().Single();
    Console.WriteLine($"HangfireDemo | {definition.Id} {definition.Cron} | Succeeded");
    Console.WriteLine($"HangfireDemo | {progress.Name}={progress.Progress}%");
}
finally
{
    await host.StopAsync();
}

public sealed class Heartbeat(ILogger<Heartbeat> logger, IProgressBarFactory progressBars) : IHangfireJob
{
    public Task RunAsync(PerformContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var progress = progressBars.Create("Heartbeat");
        var monitoring = context.Storage.GetMonitoringApi();
        var servers = monitoring.Servers().Count;
        progress.SetValue(50);
        cancellationToken.ThrowIfCancellationRequested();
        var queues = monitoring.Queues().Count;
        logger.LogInformation("心跳 {JobId} 发现 {Servers} 台服务器和 {Queues} 个队列",
            context.BackgroundJob.Id, servers, queues);
        progress.SetValue(100);
        return Task.CompletedTask;
    }
}
