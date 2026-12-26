using Microsoft.Extensions.Caching.Memory;

namespace ZStack.Caching;

internal sealed class MemoryStore : ICacheStore, IDisposable
{
    // 独享容量预算，不为宿主中其他 IMemoryCache 使用者附加 Size 要求。
    private const long Budget = 64 * 1024 * 1024;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = Budget });

    public Task<CacheData?> ReadAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CacheData? result = null;
        if (_cache.TryGetValue<Entry>(key, out var entry) && entry is not null)
        {
            var ttl = entry.Deadline - DateTimeOffset.UtcNow;
            if (ttl > TimeSpan.Zero)
            {
                result = new CacheData(entry.Bytes, entry.Sliding is { } idle && idle < ttl ? idle : ttl);
            }
        }
        return Task.FromResult(result);
    }

    public Task WriteAsync(string key, byte[] bytes, CacheExpiration expiration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var size = bytes.LongLength + key.Length * sizeof(char) + 128;
        if (size > Budget)
        {
            throw new ArgumentException("单个缓存条目超过内存缓存容量。");
        }
        var entry = new Entry(bytes, DateTimeOffset.UtcNow + expiration.Lifetime, expiration.Sliding);
        _cache.Set(key, entry, new MemoryCacheEntryOptions
        {
            AbsoluteExpiration = entry.Deadline,
            SlidingExpiration = entry.Sliding,
            Size = size
        });
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _cache.Remove(key);
        return Task.CompletedTask;
    }

    public void Dispose() => _cache.Dispose();

    private sealed record Entry(byte[] Bytes, DateTimeOffset Deadline, TimeSpan? Sliding);
}
