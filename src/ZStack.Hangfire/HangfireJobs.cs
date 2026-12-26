using Cronos;
using Hangfire;
using Hangfire.Common;
using Hangfire.Server;
using Hangfire.States;

namespace ZStack.Hangfire;

/// <summary>在独立 DI 作用域中执行的后台任务。</summary>
public interface IHangfireJob
{
    /// <summary>Hangfire 在执行时注入当前任务上下文与可取消的令牌。</summary>
    Task RunAsync(PerformContext context, CancellationToken cancellationToken);
}

/// <summary>使用当前宿主的 Hangfire 客户端调度强类型任务。</summary>
public static class HangfireJobs
{
    /// <summary>立即投递，返回持久化任务 ID。过滤器取消创建时返回 null。</summary>
    public static string? EnqueueJob<TJob>(this IBackgroundJobClient client, string queue = "default")
        where TJob : class, IHangfireJob
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.Create(Describe<TJob>(queue), new EnqueuedState(queue));
    }

    /// <summary>延迟投递，返回持久化任务 ID。过滤器取消创建时返回 null。</summary>
    public static string? ScheduleJob<TJob>(this IBackgroundJobClient client, TimeSpan delay, string queue = "default")
        where TJob : class, IHangfireJob
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        return client.Create(Describe<TJob>(queue), new ScheduledState(delay));
    }

    internal static Job Describe<TJob>(string queue) where TJob : class, IHangfireJob
    {
        if (typeof(TJob).IsAbstract)
        {
            throw new ArgumentException("后台任务必须是具体类型。", nameof(TJob));
        }
        if (!HangfireServerOptions.ValidQueue(queue))
        {
            throw new ArgumentException("队列名只允许小写英文字母、数字、连字符和下划线。", nameof(queue));
        }

        // 将队列持久化在 Job 上，延迟调度和重试都要保留原始队列。
        return Job.FromExpression<TJob>(job => job.RunAsync(null!, CancellationToken.None),
            queue == EnqueuedState.DefaultQueue ? null : queue);
    }
}

internal sealed record RecurringDefinition(string JobId, Job Job, string Cron, TimeZoneInfo TimeZone)
{
    public static RecurringDefinition Create<TJob>(string jobId, string cron, TimeZoneInfo timeZone, string queue)
        where TJob : class, IHangfireJob
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(cron);
        ArgumentNullException.ThrowIfNull(timeZone);
        if (jobId.Trim() != jobId || jobId.Any(char.IsControl))
        {
            throw new ArgumentException("周期任务 ID 不允许控制字符或首尾空格。", nameof(jobId));
        }

        var fields = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length is not (5 or 6) ||
            !CronExpression.TryParse(cron, fields.Length == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard, out _))
        {
            throw new ArgumentException("请提供有效的五段或六段 Cron 表达式。", nameof(cron));
        }

        // 持久化的是时区 ID，确保其他执行器可以按 ID 还原。
        return new(jobId, HangfireJobs.Describe<TJob>(queue), cron, TimeZoneInfo.FindSystemTimeZoneById(timeZone.Id));
    }

    public void Register(IRecurringJobManager manager) =>
        manager.AddOrUpdate(JobId, Job, Cron, new RecurringJobOptions { TimeZone = TimeZone });
}
