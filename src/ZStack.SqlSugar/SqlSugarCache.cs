using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace ZStack.SqlSugar;

// 不在事务中读取共享查询结果或缓存未提交的数据。映射缓存不绑定事务。
internal sealed class SqlSugarCache(MemoryCache cache, IAdo? ado = null) : ICacheService
{
    private bool InTransaction => ado?.Transaction is not null;

    public void Add<V>(string key, V value) => Add(key, value, int.MaxValue);

    public void Add<V>(string key, V value, int cacheDurationInSeconds)
    {
        if (InTransaction)
        {
            return;
        }

        if (cacheDurationInSeconds <= 0)
        {
            cache.Remove(key);
            return;
        }

        cache.Set(key, value, TimeSpan.FromSeconds(cacheDurationInSeconds));
    }

    public bool ContainsKey<V>(string key) => !InTransaction && cache.TryGetValue(key, out _);

    public V Get<V>(string key) => InTransaction ? default! : cache.Get<V>(key)!;

    public IEnumerable<string> GetAllKey<V>() =>
        InTransaction ? [] : cache.Keys.OfType<string>().Where(ContainsKey<V>).ToArray();

    public void Remove<V>(string key) => cache.Remove(key);

    public V GetOrCreate<V>(string key, Func<V> create, int cacheDurationInSeconds = int.MaxValue)
    {
        if (InTransaction)
        {
            return create();
        }

        if (cache.TryGetValue<V>(key, out var cached))
        {
            return cached!;
        }

        var value = create();
        Add(key, value, cacheDurationInSeconds);
        return value;
    }
}
