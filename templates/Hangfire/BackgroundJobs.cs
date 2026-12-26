using Hangfire.Console.Extensions;
#if (!PersistentStorage)
using Hangfire.InMemory;
#endif
using Hangfire.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
#if (HangfireSerilog)
using Serilog;
using ZStack.Hangfire.Serilog;
#endif
using ZStack.Hangfire;
using ZStack.Hangfire.Console;
#if (HangfireStorage == "redis")
using ZStack.Hangfire.Redis;
#elif (HangfireStorage == "postgresql")
using ZStack.Hangfire.PostgreSql;
#elif (HangfireStorage == "sqlserver")
using ZStack.Hangfire.SqlServer;
#endif

public static class BackgroundJobs
{
    public const string HeartbeatId = "zstack-template-heartbeat";

    public static void AddBackgroundJobs(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("Hangfire");
#if (!PersistentStorage)
        services.AddZStackHangfire(_ => new InMemoryStorage(), section);
#else
        var connection = configuration.GetConnectionString("Jobs")
            ?? throw new InvalidOperationException("请通过机密配置提供 ConnectionStrings:Jobs。");
#if (HangfireStorage == "redis")
        services.AddZStackHangfireRedis(connection, section, options =>
            options.Prefix = configuration["JobStorage:Prefix"] ?? "zstack:jobs:");
#elif (HangfireStorage == "postgresql")
        services.AddZStackHangfirePostgreSql(connection, section, options =>
        {
            options.SchemaName = configuration["JobStorage:SchemaName"] ?? "hangfire";
            options.PrepareSchemaIfNecessary = configuration.GetValue<bool>("JobStorage:PrepareSchemaIfNecessary");
        });
#elif (HangfireStorage == "sqlserver")
        services.AddZStackHangfireSqlServer(connection, section, options =>
        {
            options.SchemaName = configuration["JobStorage:SchemaName"] ?? "HangFire";
            options.PrepareSchemaIfNecessary = configuration.GetValue<bool>("JobStorage:PrepareSchemaIfNecessary");
        });
#endif
#endif
        services.AddHeartbeat();
    }

    public static void AddHeartbeat(this IServiceCollection services)
    {
#if (HangfireSerilog)
        services.AddZStackHangfireSerilog();
        services.AddSerilog((sp, logger) => logger.WriteTo.ZStackHangfire(sp),
            preserveStaticLogger: true, writeToProviders: true);
#else
        services.AddZStackHangfireConsole();
#endif
        services.AddZStackRecurringJob<Heartbeat>(HeartbeatId, "*/5 * * * *", TimeZoneInfo.Utc)
            .AddZStackHangfireServer();
    }
}

public sealed class Heartbeat(ILogger<Heartbeat> logger, IProgressBarFactory bars) : IHangfireJob
{
    public Task RunAsync(PerformContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var progress = bars.Create("Heartbeat");
        progress.SetValue(50);
        logger.LogInformation("心跳任务 {JobId} 执行于 {Time}", context.BackgroundJob.Id, DateTimeOffset.UtcNow);
        progress.SetValue(100);
        return Task.CompletedTask;
    }
}
