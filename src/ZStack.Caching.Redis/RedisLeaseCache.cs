using System.Text;
using StackExchange.Redis;

namespace ZStack.Caching.Redis;

/// <summary>
/// 使用独立键空间的二进制缓存。读取不续期，只有持有对应租约的调用方才能发布新值。
/// 与通用缓存共用连接时由 AddZStackRedisCache 注册，内容保护和刷新时机由业务方决定。
/// </summary>
public sealed class RedisLeaseCache
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Func<IDatabase> _database;
    private readonly string _prefix;

    internal RedisLeaseCache(Func<IDatabase> database, string prefix)
    {
        _database = database;
        _prefix = prefix;
    }

    /// <summary>使用宿主提供的连接和独占前缀。连接生命周期由宿主管理。</summary>
    public RedisLeaseCache(IConnectionMultiplexer connection, string prefix, int database = -1)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        if (prefix.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '{' or '}'))
            throw new ArgumentException("租约缓存前缀不能包含空白、控制字符或大括号。", nameof(prefix));
        Utf8.GetByteCount(prefix);
        ArgumentOutOfRangeException.ThrowIfLessThan(database, -1);
        var db = connection.GetDatabase(database);
        _database = () => db;
        _prefix = prefix;
    }

    /// <summary>返回用于绑定密文的完整键名。业务键需要非空 Redis 哈希标签，例如 orders:{42}。</summary>
    public string GetStorageKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var open = key.IndexOf('{');
        if (open < 0 || key.IndexOf('}', open + 1) <= open + 1 || key.EndsWith(":lock", StringComparison.Ordinal))
            throw new ArgumentException("请提供带非空哈希标签且不以 :lock 结尾的业务键。", nameof(key));
        Utf8.GetByteCount(key);
        return _prefix + ":" + key;
    }

    /// <summary>读取快照，不存在时返回 null。</summary>
    public Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        CacheDiagnostics.ObserveAsync<byte[]?>("redis", "get", cancellationToken, async () =>
        {
            var name = GetStorageKey(key);
            var db = _database();
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = (byte[]?)await db.StringGetAsync(name).WaitAsync(cancellationToken);
            return (bytes, bytes is null ? "miss" : "hit");
        });

    /// <summary>尝试获取租约，被占用时返回 null。期限为 1 毫秒至 365 天的整毫秒。成功后需再次读取，使用 await using 释放租约。</summary>
    public async Task<Lease?> TryAcquireAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var name = GetStorageKey(key);
        var expiry = new CacheExpiration(lifetime).Validate();
        var db = _database();
        var owner = Guid.NewGuid().ToString("N");
        cancellationToken.ThrowIfCancellationRequested();
        // 已发出的加锁命令等待实际结果，防止取消后遗留一个无人持有的锁。
        if (!await db.LockTakeAsync(name + ":lock", owner, expiry.Lifetime))
            return null;
        return new Lease(db, name, owner);
    }

    /// <summary>单个键的写入租约。释放或发布时会核对当前所有者。</summary>
    public sealed class Lease : IAsyncDisposable
    {
        private const string Publish = """
            if redis.call('GET', KEYS[1]) ~= ARGV[1] then return 0 end
            redis.call('SET', KEYS[2], ARGV[2], 'PX', ARGV[3])
            redis.call('DEL', KEYS[1])
            return 1
            """;

        private readonly IDatabase _db;
        private readonly string _name;
        private readonly string _owner;
        private bool _released;

        internal Lease(IDatabase db, string name, string owner) => (_db, _name, _owner) = (db, name, owner);

        /// <summary>原子校验租约、写入快照并释放锁。有效期为 1 毫秒至 365 天的整毫秒。失去租约返回 false，保留当前值。</summary>
        public Task<bool> TryPublishAsync(byte[] value, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            CacheDiagnostics.ObserveAsync<bool>("redis", "set", cancellationToken, async () =>
            {
                ArgumentNullException.ThrowIfNull(value);
                if (_released)
                    return (false, "error");
                var expiry = new CacheExpiration(lifetime).Validate();
                var result = await _db.ScriptEvaluateAsync(Publish, [_name + ":lock", _name],
                    [_owner, value, (long)expiry.Lifetime.TotalMilliseconds]);
                var published = (long)result == 1;
                _released = true;
                return (published, published ? "ok" : "error");
            });

        /// <inheritdoc/>
        public async ValueTask DisposeAsync()
        {
            if (!_released)
            {
                await _db.LockReleaseAsync(_name + ":lock", _owner);
                _released = true;
            }
        }
    }
}
