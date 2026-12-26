using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace ZStack.Ids.Redis;

/// <summary>仅在 Redis WorkerId 租约有效时发号。实例只能启动一次，失租后需重新启动宿主。</summary>
public sealed class RedisIdGenerator : IIdGenerator, IHostedService, IDisposable
{
    private enum Phase { Created, Starting, Active, Lost, Stopped }

    private sealed class LeaseClock(RedisIdGenerator source) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => source.CurrentTime();
    }

    private readonly Lock _gate = new();
    private readonly IWorkerLeaseStore _store;
    private readonly WorkerPolicy _policy;
    private readonly TimeProvider _clock;
    private readonly ILogger<RedisIdGenerator>? _logger;
    private readonly string _owner = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();
    private Phase _phase;
    private bool _disposed;
    private int? _worker;
    private long _request;
    private long _response;
    private long _server;
    private long _lastTime;
    private SnowflakeIdGenerator? _generator;
    private Task _renewals = Task.CompletedTask;

    /// <summary>创建独立发号器。调用者持有连接并负责调用 StartAsync 和 StopAsync。</summary>
    public RedisIdGenerator(IConnectionMultiplexer connection, RedisWorkerOptions options, SnowflakeOptions? format = null)
        : this(connection, (options ?? throw new ArgumentNullException(nameof(options))).Freeze(format), null)
    {
    }

    internal RedisIdGenerator(IConnectionMultiplexer connection, WorkerPolicy policy, ILogger<RedisIdGenerator>? logger)
        : this(new RedisWorkerStore(connection, policy), policy, TimeProvider.System, logger)
    {
    }

    internal RedisIdGenerator(IWorkerLeaseStore store, WorkerPolicy policy, TimeProvider clock,
        ILogger<RedisIdGenerator>? logger = null)
    {
        _store = store;
        _policy = policy;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>当前可用的节点号。启动前、已失租或停止后返回 null。</summary>
    public int? WorkerId
    {
        get
        {
            lock (_gate)
            {
                return Active() ? _worker : null;
            }
        }
    }

    /// <summary>等待租约确认后才完成启动。所有候选节点不可用时抛出异常。</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        CancellationToken stopping;
        lock (_gate)
        {
            if (_phase != Phase.Created)
            {
                throw new InvalidOperationException("Redis 发号器不能重复启动。");
            }
            _phase = Phase.Starting;
            stopping = _stop.Token;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, cancellationToken);
        try
        {
            var count = _policy.Last - _policy.First + 1;
            var offset = Random.Shared.Next(count);
            for (var i = 0; i < count; i++)
            {
                var worker = _policy.First + (offset + i) % count;
                linked.Token.ThrowIfCancellationRequested();
                var request = _clock.GetTimestamp();
                var grant = await _store.GrantAsync(worker, _owner, false, linked.Token).ConfigureAwait(false);
                if (grant is null)
                {
                    continue;
                }

                lock (_gate)
                {
                    linked.Token.ThrowIfCancellationRequested();
                    _worker = worker;
                    SetGrant(request, grant.Value);
                    _generator = new SnowflakeIdGenerator(worker, _policy.Format, new LeaseClock(this));
                    _phase = Phase.Active;
                    _renewals = RenewLoopAsync(worker, stopping);
                }
                return;
            }

            throw new InvalidOperationException("没有可租用的 WorkerId。请检查节点占用、保护期和编号范围。");
        }
        catch
        {
            lock (_gate)
            {
                if (_phase != Phase.Stopped)
                {
                    _phase = Phase.Lost;
                }
            }
            throw;
        }
    }

    /// <inheritdoc/>
    public long NextId()
    {
        lock (_gate)
        {
            if (!Active())
            {
                throw LeaseUnavailable();
            }

            var id = _generator!.NextId();
            // 线程可能在发号过程中暂停，返回前重新确认截止时间。
            return Active() ? id : throw LeaseUnavailable();
        }
    }

    private async Task RenewLoopAsync(int worker, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(_policy.Interval, _clock, token).ConfigureAwait(false);
                lock (_gate)
                {
                    if (!Active())
                    {
                        return;
                    }
                }

                var request = _clock.GetTimestamp();
                var grant = await _store.GrantAsync(worker, _owner, true, token).ConfigureAwait(false);
                lock (_gate)
                {
                    // 迟到的续租响应不得使已经过期或停止的实例重新可用。
                    if (!Active())
                    {
                        return;
                    }
                    if (grant is null || grant.Value < _server)
                    {
                        LoseLease();
                        return;
                    }
                    SetGrant(request, grant.Value);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            lock (_gate)
            {
                LoseLease();
            }
        }
    }

    private void SetGrant(long request, long server)
    {
        var response = _clock.GetTimestamp();
        var timestamp = server - _policy.Format.Epoch.ToUnixTimeMilliseconds();
        var timestampBits = 63 - _policy.Format.WorkerIdBits - _policy.Format.SequenceBits;
        if (timestamp < 0 || timestamp >= (1L << timestampBits))
        {
            throw new InvalidOperationException("Redis 时间超出雪花纪元和位宽允许的范围。");
        }
        if (response < request || _clock.GetElapsedTime(request, response) >= _policy.LocalLifetime)
        {
            throw LeaseUnavailable();
        }

        _request = request;
        _response = response;
        _server = server;
    }

    private bool Active() => Active(_clock.GetTimestamp());

    private bool Active(long now)
    {
        if (_phase != Phase.Active)
        {
            return false;
        }
        if (now < _response || _clock.GetElapsedTime(_request, now) >= _policy.LocalLifetime)
        {
            LoseLease();
            return false;
        }
        return true;
    }

    private DateTimeOffset CurrentTime()
    {
        // 从响应开始计算时间戳，从请求开始扣减有效期。网络延迟只会缩短本地可用窗口。
        var now = _clock.GetTimestamp();
        if (!Active(now))
        {
            throw LeaseUnavailable();
        }
        var elapsed = _clock.GetElapsedTime(_response, now);
        // 续租时小幅网络抖动不能让发号器倒退到已用过的序号。
        _lastTime = Math.Max(_lastTime, _server + elapsed.Ticks / TimeSpan.TicksPerMillisecond);
        return DateTimeOffset.FromUnixTimeMilliseconds(_lastTime);
    }

    private void LoseLease()
    {
        if (_phase == Phase.Active)
        {
            _phase = Phase.Lost;
            _logger?.LogError("WorkerId {WorkerId} 租约失效，已停止发号。", _worker);
        }
    }

    private static InvalidOperationException LeaseUnavailable() =>
        new("无法确认 Redis WorkerId 租约有效，拒绝发号。");

    /// <summary>立即停止本地发号，等待续租停止后按所有者释放租约。</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        int? worker;
        lock (_gate)
        {
            if (_phase == Phase.Stopped)
            {
                return;
            }

            _phase = Phase.Stopped;
            worker = _worker;
            _stop.Cancel();
        }

        await _renewals.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (worker is { } id)
        {
            try
            {
                await _store.ReleaseAsync(id, _owner, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is RedisException or TimeoutException or ObjectDisposedException)
            {
                _logger?.LogWarning("WorkerId {WorkerId} 未能主动释放，等待租约到期。", id);
            }
        }
    }

    /// <summary>停止本地发号。未执行 StopAsync 时由 Redis 的到期时间回收租约。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _phase = Phase.Stopped;
            _disposed = true;
            _stop.Cancel();
            _stop.Dispose();
        }
    }
}
