namespace ZStack.Ids.Redis;

/// <summary>同一 ID 空间必须使用相同 Redis、逻辑库、键前缀、纪元与位宽。</summary>
public sealed class RedisWorkerOptions
{
    /// <summary>由应用显式指定。例如 orders:production。前缀同时用作 Redis Cluster 的哈希标签。</summary>
    public string KeyPrefix { get; set; } = "";

    /// <summary>Redis 逻辑库，默认 -1 表示沿用连接配置。</summary>
    public int Database { get; set; } = -1;

    /// <summary>可租用的最小节点编号，默认 0。</summary>
    public int FirstWorkerId { get; set; }

    /// <summary>可租用的最大节点编号，包含该值。默认使用位宽范围内从起点开始的至多 1024 个编号。</summary>
    public int? LastWorkerId { get; set; }

    /// <summary>Redis 租期，默认 15 秒。</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>续租间隔，同时作为本地截止时间的安全余量，默认 5 秒。</summary>
    public TimeSpan RenewInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>预留时间区间结束后的附加保护期，默认 2 秒。主动释放也保留该保护。</summary>
    public TimeSpan ReuseDelay { get; set; } = TimeSpan.FromSeconds(2);

    internal WorkerPolicy Freeze(SnowflakeOptions? format)
    {
        format ??= new SnowflakeOptions();
        var max = format.MaxWorkerId;
        if (string.IsNullOrEmpty(KeyPrefix) || KeyPrefix.Length > 128 ||
            KeyPrefix.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or '_' or '.')))
        {
            throw new ArgumentException("需要独立的 Redis 键前缀，限 1 至 128 个英文字母、数字和 : - _ .。", nameof(KeyPrefix));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(Database, -1);
        if (FirstWorkerId < 0 || FirstWorkerId > max)
        {
            throw new ArgumentOutOfRangeException(nameof(FirstWorkerId));
        }
        var last = LastWorkerId ?? Math.Min(max, FirstWorkerId + 1023);
        if (last < FirstWorkerId || last > max)
        {
            throw new ArgumentOutOfRangeException(nameof(LastWorkerId), "结束 WorkerId 必须不小于起点且在布局范围内。");
        }

        ValidateMilliseconds(LeaseDuration, 300, nameof(LeaseDuration));
        ValidateMilliseconds(RenewInterval, 100, nameof(RenewInterval));
        ValidateMilliseconds(ReuseDelay, 1, nameof(ReuseDelay));
        if (RenewInterval * 3 > LeaseDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(RenewInterval), "续租间隔不得超过租期的三分之一。");
        }

        return new WorkerPolicy(KeyPrefix, Database, FirstWorkerId, last, LeaseDuration, RenewInterval, ReuseDelay, format);
    }

    private static void ValidateMilliseconds(TimeSpan duration, int minimum, string name)
    {
        if (duration.Ticks % TimeSpan.TicksPerMillisecond != 0 ||
            duration < TimeSpan.FromMilliseconds(minimum) || duration > TimeSpan.FromDays(1))
        {
            throw new ArgumentOutOfRangeException(name, $"时长必须为整毫秒，范围为 {minimum} 毫秒至 1 天。");
        }
    }
}

internal sealed record WorkerPolicy(string Prefix, int Database, int First, int Last, TimeSpan Lease,
    TimeSpan Interval, TimeSpan Reuse, SnowflakeOptions Format)
{
    public TimeSpan LocalLifetime => Lease - Interval;
}
