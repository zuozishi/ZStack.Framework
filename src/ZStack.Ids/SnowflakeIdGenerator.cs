using System.Diagnostics;

namespace ZStack.Ids;

/// <summary>单个 WorkerId 的线程安全雪花发号器。调用方负责跨进程独占该编号。</summary>
public sealed class SnowflakeIdGenerator : IIdGenerator
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _clock;
    private readonly long _epoch;
    private readonly int _timestampShift;
    private readonly long _timestampLimit;
    private readonly long _worker;
    private readonly int _sequenceLimit;
    private readonly TimeSpan _wait;
    private long _last = -1;
    private int _sequence;

    /// <summary>创建独立实例。WorkerId 必须显式传入，重启和重新分配时须避免时间区间重叠。</summary>
    public SnowflakeIdGenerator(int workerId, SnowflakeOptions? options = null, TimeProvider? timeProvider = null)
    {
        options ??= new SnowflakeOptions();
        options.ValidateWorker(workerId);

        _clock = timeProvider ?? TimeProvider.System;
        _epoch = options.Epoch.ToUnixTimeMilliseconds();
        _timestampShift = options.WorkerIdBits + options.SequenceBits;
        _timestampLimit = 1L << (63 - _timestampShift);
        _worker = (long)workerId << options.SequenceBits;
        _sequenceLimit = 1 << options.SequenceBits;
        _wait = options.SequenceWaitTimeout;
    }

    /// <inheritdoc/>
    public long NextId()
    {
        lock (_gate)
        {
            var timestamp = ReadTimestamp();
            if (timestamp == _last && _sequence == _sequenceLimit)
            {
                // 使用独立的单调计时器。即使业务时钟冻结也不会死循环或提前占用未来时间。
                var start = Stopwatch.GetTimestamp();
                do
                {
                    if (Stopwatch.GetElapsedTime(start) >= _wait)
                    {
                        throw new InvalidOperationException("当前毫秒内的雪花序列已耗尽。");
                    }
                    Thread.Sleep(1);
                    timestamp = ReadTimestamp();
                }
                while (timestamp == _last);
            }

            if (timestamp != _last)
            {
                _last = timestamp;
                _sequence = timestamp == 0 && _worker == 0 ? 1 : 0;
            }

            return (timestamp << _timestampShift) | _worker | (uint)_sequence++;
        }
    }

    private long ReadTimestamp()
    {
        var value = _clock.GetUtcNow().ToUnixTimeMilliseconds() - _epoch;
        if (value < 0 || value >= _timestampLimit)
        {
            throw new InvalidOperationException("当前时间超出雪花纪元和位宽允许的范围。");
        }
        if (value < _last)
        {
            throw new InvalidOperationException("时钟已回拨，恢复到上次发号时间之前拒绝发号。");
        }

        return value;
    }
}
