namespace ZStack.Caching;

/// <summary>按宿主注册的异步缓存。同一前缀内的每个键应始终使用相同的 JSON 契约。</summary>
public interface IZStackCache
{
    /// <summary>读取快照。命中时续滑动窗口，返回续期后的剩余时间。未命中与缓存的 null 可区分。</summary>
    Task<CacheResult<T>> GetAsync<T>(string key, CancellationToken cancellationToken = default);

    /// <summary>覆盖条目并重新计时。未指定过期策略时使用宿主默认值。</summary>
    Task SetAsync<T>(string key, T value, CacheExpiration? expiration = null, CancellationToken cancellationToken = default);

    /// <summary>未命中时在当前宿主内按键串行回源。工厂不得递归获取或修改同一键。</summary>
    Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory,
        CacheExpiration? expiration = null, CancellationToken cancellationToken = default);

    /// <summary>按键删除。键不存在时同样成功。</summary>
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>缓存读取结果。未命中时 Value 是类型默认值，TimeToLive 为 null。</summary>
public readonly record struct CacheResult<T>(bool Found, T? Value, TimeSpan? TimeToLive);

/// <summary>单次写入的有效期，精度为毫秒。滑动续期不会突破从写入起算的最长寿命。</summary>
/// <param name="Lifetime">最长寿命，1 毫秒到 365 天。</param>
/// <param name="Sliding">可选空闲时限，不得超过最长寿命。</param>
public sealed record CacheExpiration(TimeSpan Lifetime, TimeSpan? Sliding = null)
{
    internal CacheExpiration Validate()
    {
        if (Lifetime < TimeSpan.FromMilliseconds(1) || Lifetime > TimeSpan.FromDays(365) ||
            Lifetime.Ticks % TimeSpan.TicksPerMillisecond != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Lifetime), "缓存寿命需为整毫秒，范围 1 毫秒到 365 天。");
        }
        if (Sliding is { } idle && (idle < TimeSpan.FromMilliseconds(1) || idle > Lifetime ||
            idle.Ticks % TimeSpan.TicksPerMillisecond != 0))
        {
            throw new ArgumentOutOfRangeException(nameof(Sliding), "滑动时限需为正整毫秒且不超过缓存寿命。");
        }
        return this;
    }
}
