using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace ZStack.Hangfire;

/// <summary>本宿主的 Hangfire 策略。存储和启用的角色由应用显式选择。</summary>
public sealed class HangfireOptions
{
    /// <summary>失败后的自动重试次数。设为零关闭自动重试。</summary>
    public int RetryAttempts { get; set; } = 10;

    /// <summary>每次重试的等待秒数。省略时使用 Hangfire 的退避算法。</summary>
    public int[]? RetryDelaysInSeconds { get; set; }

    /// <summary>执行服务器的设置。提供配置不会启动服务器。</summary>
    public HangfireServerOptions Server { get; set; } = new();

    /// <summary>可选的 Hangfire.Console 配置节，由进度条扩展绑定和校验。</summary>
    public IConfigurationSection? Console { get; set; }

    internal void Bind(IConfigurationSection section)
    {
        try
        {
            if (section.Value is not null || section["Server"] is not null || section["Console"] is not null ||
                section["Server:Queues"] is not null || section["RetryDelaysInSeconds"] is not null)
            {
                throw new OptionsValidationException(Options.DefaultName, typeof(HangfireOptions),
                    ["Hangfire、Server 和 Console 应为对象，Queues 和 RetryDelaysInSeconds 应为数组。"]);
            }
            section.Bind(this, binder => binder.ErrorOnUnknownConfiguration = true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException)
        {
            // 绑定异常可能包含旧连接串等敏感配置。
            throw new OptionsValidationException(Options.DefaultName, typeof(HangfireOptions),
                ["Hangfire 配置包含未知的字段或无效值，请检查字段名和类型。"]);
        }
    }

    internal bool ValidRetry() => RetryAttempts >= 0 && (RetryDelaysInSeconds is null ||
        RetryDelaysInSeconds.Length == RetryAttempts && RetryDelaysInSeconds.All(seconds => seconds >= 0));
}

/// <summary>Hangfire 执行服务器参数。</summary>
public sealed class HangfireServerOptions
{
    /// <summary>服务器名称，默认由 Hangfire 生成。</summary>
    public string? ServerName { get; set; }

    /// <summary>并发工作线程数，默认取处理器数量的五倍，最多 20 个。</summary>
    public int WorkerCount { get; set; } = Math.Min(Environment.ProcessorCount * 5, 20);

    /// <summary>监听的队列，省略时只监听 default。</summary>
    public string[]? Queues { get; set; }

    /// <summary>轮询延迟任务的间隔。</summary>
    public TimeSpan SchedulePollingInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>检查已取消任务的间隔。</summary>
    public TimeSpan CancellationCheckInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>向存储报告执行器存活状态的间隔。</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>检查失联执行器的间隔。</summary>
    public TimeSpan ServerCheckInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>判定执行器失联的超时，必须长于心跳间隔。</summary>
    public TimeSpan ServerTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>停止接收新任务到请求取消执行中任务的等待时间。</summary>
    public TimeSpan StopTimeout { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>关闭服务器的等待时间。</summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(15);

    internal bool Valid() =>
        (ServerName is null || !string.IsNullOrWhiteSpace(ServerName)) && WorkerCount > 0 &&
        ValidInterval(SchedulePollingInterval) && ValidInterval(CancellationCheckInterval) &&
        ValidInterval(HeartbeatInterval) && ValidInterval(ServerCheckInterval) && ValidInterval(StopTimeout) &&
        ValidInterval(ServerTimeout) && ServerTimeout > HeartbeatInterval &&
        ValidInterval(ShutdownTimeout) && (Queues is null || Queues.Length > 0 &&
            Queues.All(ValidQueue) && Queues.Distinct(StringComparer.Ordinal).Count() == Queues.Length);

    internal static bool ValidQueue(string? queue) => !string.IsNullOrEmpty(queue) &&
        queue.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-');

    private static bool ValidInterval(TimeSpan value) => value.TotalMilliseconds is >= 1 and <= int.MaxValue;
}
