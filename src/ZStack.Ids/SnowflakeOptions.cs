namespace ZStack.Ids;

/// <summary>所有参与同一 ID 空间的生产者必须使用相同纪元和位宽。</summary>
public sealed record SnowflakeOptions
{
    /// <summary>毫秒时间戳的起点，默认 UTC 2024-01-01。</summary>
    public DateTimeOffset Epoch { get; init; } = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>节点位宽。默认 10 位，对应编号 0 至 1023。</summary>
    public int WorkerIdBits { get; init; } = 10;

    /// <summary>每节点每毫秒的序列位宽。默认 12 位，对应 4096 个序号。</summary>
    public int SequenceBits { get; init; } = 12;

    /// <summary>序列已满时等待下一毫秒的最长时间。零表示立即失败。</summary>
    public TimeSpan SequenceWaitTimeout { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>允许的最大 WorkerId。</summary>
    public int MaxWorkerId
    {
        get
        {
            Validate();
            return (1 << WorkerIdBits) - 1;
        }
    }

    /// <summary>验证位宽、纪元精度和序列等待时间。</summary>
    public void Validate()
    {
        if (Epoch.Ticks % TimeSpan.TicksPerMillisecond != 0)
        {
            throw new ArgumentException("纪元必须对齐到毫秒。", nameof(Epoch));
        }
        if (WorkerIdBits is < 1 or > 22)
        {
            throw new ArgumentOutOfRangeException(nameof(WorkerIdBits), "节点位宽必须为 1 到 22。");
        }
        if (SequenceBits is < 1 or > 22 || WorkerIdBits + SequenceBits > 31)
        {
            throw new ArgumentOutOfRangeException(nameof(SequenceBits), "序列位宽必须为 1 到 22，至少保留 32 位时间戳。");
        }
        if (SequenceWaitTimeout < TimeSpan.Zero || SequenceWaitTimeout > TimeSpan.FromSeconds(1))
        {
            throw new ArgumentOutOfRangeException(nameof(SequenceWaitTimeout), "序列等待时间必须为 0 到 1 秒。");
        }
    }

    internal void ValidateWorker(int workerId)
    {
        var maximum = MaxWorkerId;
        if (workerId < 0 || workerId > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(workerId), $"WorkerId 必须为 0 到 {maximum}。");
        }
    }

    /// <summary>按本布局还原时间戳、节点号和序列。不能据此判断 ID 是否由可信服务生成。</summary>
    public (DateTimeOffset Timestamp, int WorkerId, int Sequence) Decode(long id)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        var worker = (int)((id >> SequenceBits) & MaxWorkerId);
        var sequence = (int)(id & ((1 << SequenceBits) - 1));
        var time = (id >> (WorkerIdBits + SequenceBits)) + Epoch.ToUnixTimeMilliseconds();
        return (DateTimeOffset.FromUnixTimeMilliseconds(time), worker, sequence);
    }
}
