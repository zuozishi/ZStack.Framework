using System.Security.Cryptography;
using System.Text;
using SqlSugar;
using ZStack.Caching;

namespace ZStack.SqlSugar.Caching;

internal sealed class QueryCache(IZStackCache cache, IAdo ado, string scope, string configId) : ICacheService
{
    private const string Header = "SqlSugarDataCache.";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly CacheExpiration VersionLifetime = new(TimeSpan.FromDays(365));
    private readonly string _versionKey = "sqlsugar:v1:" + Digest(scope + '\0' + configId);

    private bool InTransaction => ado.Transaction is not null;

    public Task InvalidateAsync(CancellationToken token)
    {
        if (InTransaction)
        {
            throw new InvalidOperationException("请在数据库事务提交后再使查询缓存失效。");
        }

        // 下一次访问会分配全新的版本。过期或内存淘汰后也不会再次选中旧版本。
        return cache.RemoveAsync(_versionKey, token);
    }

    public V GetOrCreate<V>(string key, Func<V> create, int cacheDurationInSeconds = int.MaxValue)
    {
        if (InTransaction || cacheDurationInSeconds <= 0)
        {
            return create();
        }

        var expiration = Expiration(cacheDurationInSeconds);
        return Run(async () =>
        {
            // 回源前固定版本，即使查询执行期间发生失效，结果也只会写到旧版本。
            // ICacheService 没有取消令牌。IAdo 上可能还留着已经结束的上次查询的令牌。
            var name = await NameAsync(key, queryType: typeof(V));
            return await cache.GetOrCreateAsync(name, _ => Task.FromResult(create()), expiration);
        });
    }

    public void Add<V>(string key, V value) => Add(key, value, int.MaxValue);

    public void Add<V>(string key, V value, int cacheDurationInSeconds)
    {
        if (InTransaction)
        {
            return;
        }

        if (cacheDurationInSeconds <= 0)
        {
            Remove<V>(key);
            return;
        }

        var expiration = Expiration(cacheDurationInSeconds);
        Run(async () => await cache.SetAsync(await NameAsync(key), value, expiration));
    }

    public V Get<V>(string key) => InTransaction
        ? default!
        : Run(async () => (await cache.GetAsync<V>(await NameAsync(key))).Value!);

    public bool ContainsKey<V>(string key) => !InTransaction &&
        Run(async () => (await cache.SearchKeysAsync(await NameAsync(key), 1)).Count != 0);

    public IEnumerable<string> GetAllKey<V>() => InTransaction
        ? []
        : Run(async () => await cache.SearchKeysAsync(await PrefixAsync() + "*", int.MaxValue));

    public void Remove<V>(string key)
    {
        if (!InTransaction)
        {
            Run(async () => await cache.RemoveAsync(await NameAsync(key)));
        }
    }

    private async Task<string> PrefixAsync()
    {
        var result = await cache.GetAsync<Guid>(_versionKey);
        var version = result.Found ? result.Value : await cache.GetOrCreateAsync(
            _versionKey, static _ => Task.FromResult(Guid.NewGuid()), VersionLifetime);
        return $"{_versionKey}:{version:N}:";
    }

    private async Task<string> NameAsync(string key, Type? queryType = null)
    {
        var prefix = await PrefixAsync();
        // SqlSugar 清理时传回 GetAllKey 的结果，且统一以 string 类型调用 Remove。
        if (key.StartsWith(prefix, StringComparison.Ordinal) && IsAlias(key.AsSpan(prefix.Length)))
        {
            return key;
        }

        // 同一 SQL 可能被投影为不同结果类型。完整的原生键可能包含参数、过滤条件及自定义后缀。
        return queryType is not null && key.StartsWith(Header, StringComparison.Ordinal)
            ? prefix + Tables(key) + Digest(queryType.AssemblyQualifiedName + '\0' + key)
            : prefix + Digest(key);
    }

    private static string Tables(string key)
    {
        // SqlSugar 5.1.4 的原生表级清理会匹配 ".表名."。只允许引号前连续的简单表标识符。
        var names = key.AsSpan(Header.Length);
        var end = names.IndexOfAny('[', '"', '`');
        if (end is <= 1 or > 1024 || names[end - 1] != '.')
        {
            return "";
        }
        var head = names[..end];
        var table = head[..head.IndexOf('.')];
        var quoted = names[(end + 1)..];
        if (table.IsEmpty || quoted.Length <= table.Length ||
            !quoted.StartsWith(table, StringComparison.OrdinalIgnoreCase) ||
            quoted[table.Length] != (names[end] == '[' ? ']' : names[end]))
        {
            return "";
        }
        return IsTableList(head) ? "." + head.ToString() : "";
    }

    private static bool IsAlias(ReadOnlySpan<char> name)
    {
        const int hashLength = SHA256.HashSizeInBytes * 2;
        return name.Length >= hashLength &&
            !name[^hashLength..].ContainsAnyExcept("0123456789ABCDEF") &&
            (name.Length == hashLength || (name[0] == '.' && IsTableList(name[1..^hashLength])));
    }

    private static bool IsTableList(ReadOnlySpan<char> names)
    {
        foreach (var character in names)
        {
            if (!char.IsLetterOrDigit(character) && character is not ('_' or '.'))
            {
                return false;
            }
        }
        return true;
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(text)));

    private static CacheExpiration? Expiration(int seconds) =>
        seconds == int.MaxValue ? null : new CacheExpiration(TimeSpan.FromSeconds(seconds));

    // SqlSugar 即使在 ToListAsync 路径也调用同步 ICacheService。存在同步上下文或自定义任务调度器时，
    // 整个异步调用从线程池开始，避免其延续等待正被阻塞的调用线程。同步完成的内存后端走直接路径。
    private static bool CanRunInline =>
        SynchronizationContext.Current is null && TaskScheduler.Current == TaskScheduler.Default;

    private static T Run<T>(Func<Task<T>> action) =>
        (CanRunInline ? action() : Task.Run(action)).GetAwaiter().GetResult();

    private static void Run(Func<Task> action) =>
        (CanRunInline ? action() : Task.Run(action)).GetAwaiter().GetResult();
}
