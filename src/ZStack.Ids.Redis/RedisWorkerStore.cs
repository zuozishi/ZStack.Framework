using StackExchange.Redis;

namespace ZStack.Ids.Redis;

internal interface IWorkerLeaseStore
{
    // 返回 Redis 服务器授予窗口的起始毫秒。返回 null 代表节点被占用或续租被拒。
    Task<long?> GrantAsync(int worker, string owner, bool renew, CancellationToken cancellationToken);
    Task ReleaseAsync(int worker, string owner, CancellationToken cancellationToken);
}

internal sealed class RedisWorkerStore : IWorkerLeaseStore
{
    // 两个键使用同一哈希标签。先写时间上界再写有时限的租约，即使发生部分写入也只会延迟分配。
    private const string GrantScript = """
        if redis.replicate_commands then redis.replicate_commands() end
        local layout = redis.call('HGET', KEYS[1], 'layout')
        if layout and layout ~= ARGV[1] then return -2 end
        local worker, owner = ARGV[2], ARGV[3]
        local ttl, delay = tonumber(ARGV[4]), tonumber(ARGV[5])
        local previous = tonumber(redis.call('HGET', KEYS[1], worker) or '0')
        local current = redis.call('GET', KEYS[2])
        local now = redis.call('TIME')
        local start = now[1] * 1000 + math.floor(now[2] / 1000)
        if start < tonumber(ARGV[7]) or start >= tonumber(ARGV[8]) then return -3 end
        local limit = start + ttl + delay
        if ARGV[6] == 'renew' then
            if not layout or current ~= owner or start >= previous - delay or limit < previous then
                return -1
            end
        elseif current or start < previous then
            return -1
        end
        redis.call('HSET', KEYS[1], 'layout', ARGV[1], worker, string.format('%.0f', limit))
        redis.call('PSETEX', KEYS[2], ttl, owner)
        return start
        """;

    // 仅释放仍属于本次申请的临时键，不缩短已预留的时间上界。
    private const string ReleaseScript = """
        if redis.call('GET', KEYS[1]) == ARGV[1] then
            return redis.call('DEL', KEYS[1])
        end
        return 0
        """;

    private readonly IDatabase _db;
    private readonly string _prefix;
    private readonly string _layout;
    private readonly long _epoch;
    private readonly long _timestampLimit;
    private readonly long _ttl;
    private readonly long _delay;

    public RedisWorkerStore(IConnectionMultiplexer connection, WorkerPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _db = connection.GetDatabase(policy.Database);
        _prefix = $"zstack:ids:{{{policy.Prefix}}}:";
        _ttl = (long)policy.Lease.TotalMilliseconds;
        _delay = (long)policy.Reuse.TotalMilliseconds;
        var format = policy.Format;
        _epoch = format.Epoch.ToUnixTimeMilliseconds();
        _timestampLimit = _epoch + (1L << (63 - format.WorkerIdBits - format.SequenceBits));
        _layout = FormattableString.Invariant($"v1:{_epoch}:{format.WorkerIdBits}:{format.SequenceBits}");
    }

    public async Task<long?> GrantAsync(int worker, string owner, bool renew, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var value = (long)await _db.ScriptEvaluateAsync(GrantScript,
            [_prefix + "state", LeaseKey(worker)],
            [_layout, worker, owner, _ttl, _delay, renew ? "renew" : "acquire", _epoch, _timestampLimit],
            CommandFlags.DemandMaster).WaitAsync(cancellationToken).ConfigureAwait(false);

        return value switch
        {
            -1 => null,
            -2 => throw new InvalidOperationException("该 Redis 键前缀已使用不同的雪花 ID 布局。"),
            -3 => throw new InvalidOperationException("Redis 时间超出雪花纪元和位宽允许的范围。"),
            < 0 => throw new InvalidOperationException("无法确定 Redis 租约时间。"),
            _ => value
        };
    }

    public async Task ReleaseAsync(int worker, string owner, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _db.ScriptEvaluateAsync(ReleaseScript, [LeaseKey(worker)], [owner], CommandFlags.DemandMaster)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private RedisKey LeaseKey(int worker) => _prefix + "worker:" + worker.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
