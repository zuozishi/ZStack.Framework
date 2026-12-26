using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ZStack.Caching;

internal sealed class JsonCache(CacheSettings settings, ICacheStore store) : IZStackCache
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly KeyLocks _locks = new();

    public Task<CacheResult<T>> GetAsync<T>(string key, CancellationToken cancellationToken = default) =>
        CacheDiagnostics.ObserveAsync<CacheResult<T>>(settings.Backend, "get", cancellationToken, async () =>
        {
            var entry = await ReadAsync<T>(StorageKey(key), cancellationToken);
            return (entry, entry.Found ? "hit" : "miss");
        });

    public Task SetAsync<T>(string key, T value, CacheExpiration? expiration = null, CancellationToken cancellationToken = default) =>
        CacheDiagnostics.ObserveAsync<bool>(settings.Backend, "set", cancellationToken, async () =>
        {
            var name = StorageKey(key);
            var policy = expiration?.Validate() ?? settings.Expiration;
            using var lease = await _locks.EnterAsync(name, cancellationToken);
            await WriteAsync(name, value, policy, cancellationToken);
            return (true, "ok");
        });

    public Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory,
        CacheExpiration? expiration = null, CancellationToken cancellationToken = default) =>
        CacheDiagnostics.ObserveAsync<T>(settings.Backend, "get_or_create", cancellationToken, async () =>
        {
            ArgumentNullException.ThrowIfNull(factory);
            var name = StorageKey(key);
            var policy = expiration?.Validate() ?? settings.Expiration;
            // 等待者从缓存重新读取独立快照。写入与删除也按键排队，防止本机慢回源覆盖后续更新。
            using var lease = await _locks.EnterAsync(name, cancellationToken);
            var entry = await ReadAsync<T>(name, cancellationToken);
            if (entry.Found)
            {
                return (entry.Value!, "hit");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var value = await _locks.LoadAsync(name, factory, cancellationToken);
            await WriteAsync(name, value, policy, cancellationToken);
            return (value, "miss");
        });

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default) =>
        CacheDiagnostics.ObserveAsync<bool>(settings.Backend, "remove", cancellationToken, async () =>
        {
            var name = StorageKey(key);
            using var lease = await _locks.EnterAsync(name, cancellationToken);
            await store.RemoveAsync(name, cancellationToken);
            return (true, "ok");
        });

    private string StorageKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        // 严格 UTF-8，避免两个非法代理项都被替换为相同的字符。业务键不出现在 Redis 键名中。
        return $"zstack:cache:v1:{settings.Prefix}:{Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(key)))}";
    }

    private async Task<CacheResult<T>> ReadAsync<T>(string name, CancellationToken token)
    {
        var data = await store.ReadAsync(name, token);
        if (data is null)
        {
            return default;
        }
        try
        {
            var value = JsonSerializer.Deserialize<T>(data.Bytes, settings.Json);
            return new CacheResult<T>(true, value, data.TimeToLive);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("缓存内容无法按指定的 JSON 契约读取。请检查类型和前缀版本。");
        }
    }

    private Task WriteAsync<T>(string name, T value, CacheExpiration policy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, settings.Json);
        token.ThrowIfCancellationRequested();
        return store.WriteAsync(name, bytes, policy, token);
    }
}
