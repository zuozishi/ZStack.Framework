using Hangfire;
using Hangfire.Common;
using Hangfire.Console;
using Hangfire.Console.Extensions;
using Hangfire.Console.Monitoring;
using Hangfire.InMemory;
using Hangfire.Server;
using Hangfire.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZStack.Hangfire;
using ZStack.Hangfire.Console;
using ZStack.Hangfire.SqlServer;

const string heartbeat = "zstack-template-heartbeat";
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
var section = builder.Configuration.GetSection("Hangfire");
var provider = builder.Configuration["JobStorage:Provider"] ?? "InMemory";
if (provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase))
{
    var connection = builder.Configuration.GetConnectionString("JobsSqlServer")
        ?? throw new InvalidOperationException("请提供示例专用的 ConnectionStrings:JobsSqlServer。");
    builder.Services.AddZStackHangfireSqlServer(connection, section, options =>
    {
        options.SchemaName = "zstack_heartbeat";
        options.PrepareSchemaIfNecessary = builder.Configuration.GetValue<bool>("JobStorage:PrepareSchemaIfNecessary");
    });
}
else if (provider.Equals("InMemory", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddZStackHangfire(_ => new InMemoryStorage(), section);
}
else
{
    throw new InvalidOperationException("JobStorage:Provider 仅支持 InMemory 或 SqlServer。");
}

builder.Services.AddZStackHangfireConsole()
    .AddZStackRecurringJob<Heartbeat>(heartbeat, "*/5 * * * *",
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Hong_Kong"), "heartbeat")
    .AddZStackHangfireServer();

using var host = builder.Build();
await host.StartAsync();
try
{
    var manager = host.Services.GetRequiredService<IRecurringJobManagerV2>();
    using var connection = manager.Storage.GetConnection();
    var definition = connection.GetRecurringJobs().Single(job => job.Id == heartbeat);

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
