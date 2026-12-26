using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;

namespace ZStack.Caching;

internal sealed class MemoryStore : ICacheStore, IDisposable
{
    // 独享容量预算，不为宿主中其他 IMemoryCache 使用者附加 Size 要求。
    private const long Budget = 64 * 1024 * 1024;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = Budget });

    public Task<CacheData?> ReadAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _cache.TryGetValue<Entry>(key, out var entry);
        return Task.FromResult(entry?.Read());
    }

    public Task<IReadOnlyList<string>> SearchAsync(CacheKeyPattern pattern, int limit, CancellationToken token)
    {
        var keys = new List<string>();
        IEnumerable<object> candidates = pattern.IsExact ? [pattern.LiteralPrefix] : _cache.Keys;
        foreach (string name in candidates)
        {
            token.ThrowIfCancellationRequested();
            // Keys 可能包含尚未清理的过期项。只检查有效性，不调用 Entry.Read 续期。
            if (pattern.Match(name) is { } key && _cache.TryGetValue(name, out _))
            {
                keys.Add(key);
                if (keys.Count == limit)
                {
                    break;
                }
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(keys);
    }

    public Task WriteAsync(string key, byte[] bytes, CacheExpiration expiration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var size = bytes.LongLength + key.Length * sizeof(char) + 128;
        if (size > Budget)
        {
            throw new ArgumentException("单个缓存条目超过内存缓存容量。");
        }
        var entry = new Entry(bytes, DateTimeOffset.UtcNow, expiration);
        var options = new MemoryCacheEntryOptions { AbsoluteExpiration = entry.Deadline, Size = size };
        if (expiration.Sliding is not null)
        {
            options.AddExpirationToken(entry);
        }
        _cache.Set(key, entry, options);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _cache.Remove(key);
        return Task.CompletedTask;
    }

    public void Dispose() => _cache.Dispose();

    // MemoryCache 的原生滑动策略会被 TryGetValue 续期。使用被动过期令牌让扫描只检查时间，
    // 由真正的读取推进空闲时限，过期淘汰仍由 MemoryCache 负责。
    private sealed class Entry(byte[] bytes, DateTimeOffset created, CacheExpiration expiration) : IChangeToken
    {
        public DateTimeOffset Deadline { get; } = created + expiration.Lifetime;
        private long _idleDeadline = (created + (expiration.Sliding ?? expiration.Lifetime)).UtcTicks;

        public bool ActiveChangeCallbacks => false;
        public IDisposable RegisterChangeCallback(Action<object?> callback, object? state) => default(CancellationTokenRegistration);
        public bool HasChanged => DateTimeOffset.UtcNow.UtcTicks >= Volatile.Read(ref _idleDeadline);

        public CacheData? Read()
        {
            if (expiration.Sliding is not { } idle)
            {
                var remaining = Deadline - DateTimeOffset.UtcNow;
                return remaining > TimeSpan.Zero ? new CacheData(bytes, remaining) : null;
            }
            lock (this)
            {
                var now = DateTimeOffset.UtcNow;
                if (now >= Deadline || now.UtcTicks >= _idleDeadline)
                {
                    return null;
                }
                var ttl = Deadline - now;
                if (idle < ttl)
                {
                    ttl = idle;
                }
                Volatile.Write(ref _idleDeadline, (now + ttl).UtcTicks);
                return new CacheData(bytes, ttl);
            }
        }
    }
}
