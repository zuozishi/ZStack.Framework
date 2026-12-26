using StackExchange.Redis;

namespace ZStack.Caching.Redis;

internal sealed class RedisStore(Func<IDatabase> database) : ICacheStore
{
    // 单键脚本，按 Redis 的时间计算绝对上限。值与过期信息一起更新，不会给并发覆盖后的新值续旧约。
    private const string Write = """
        local now = redis.call('TIME')
        local start = tonumber(now[1]) * 1000 + math.floor(tonumber(now[2]) / 1000)
        local lifetime, sliding = tonumber(ARGV[1]), tonumber(ARGV[2])
        redis.call('HSET', KEYS[1], 'until', start + lifetime, 'idle', sliding, 'json', ARGV[3])
        redis.call('PEXPIRE', KEYS[1], sliding > 0 and sliding or lifetime)
        return 1
        """;

    private const string Read = """
        local ttl = redis.call('PTTL', KEYS[1])
        if ttl == -2 or ttl == 0 then return nil end
        local data = redis.call('HMGET', KEYS[1], 'until', 'idle', 'json')
        local deadline, sliding = tonumber(data[1]), tonumber(data[2])
        if ttl < 0 or not deadline or not sliding or sliding < 0 or not data[3] then
            return redis.error_reply('Invalid ZStack cache entry')
        end
        if sliding > 0 then
            local now = redis.call('TIME')
            local left = deadline - tonumber(now[1]) * 1000 - math.floor(tonumber(now[2]) / 1000)
            if left <= 0 then return nil end
            ttl = math.min(sliding, left)
            redis.call('PEXPIRE', KEYS[1], ttl)
        end
        return {data[3], ttl}
        """;

    public async Task<CacheData?> ReadAsync(string key, CancellationToken token)
    {
        var db = database();
        token.ThrowIfCancellationRequested();
        var response = await db.ScriptEvaluateAsync(Read, [key]).WaitAsync(token);
        if (response.IsNull)
        {
            return null;
        }
        var fields = (RedisResult[])response!;
        return new CacheData((byte[])fields![0]!, TimeSpan.FromMilliseconds((long)fields[1]));
    }

    public async Task WriteAsync(string key, byte[] bytes, CacheExpiration expiration, CancellationToken token)
    {
        var db = database();
        token.ThrowIfCancellationRequested();
        // 命令一经发送就等待真实结果，避免提前释放同键写入锁。取消无法撤回已经发往 Redis 的命令。
        await db.ScriptEvaluateAsync(Write, [key],
            [(long)expiration.Lifetime.TotalMilliseconds, (long)(expiration.Sliding?.TotalMilliseconds ?? 0), bytes]);
    }

    public async Task RemoveAsync(string key, CancellationToken token)
    {
        var db = database();
        token.ThrowIfCancellationRequested();
        await db.KeyDeleteAsync(key);
    }
}
