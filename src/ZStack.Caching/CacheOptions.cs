using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace ZStack.Caching;

/// <summary>宿主缓存配置。注册时校验并固定快照。</summary>
public sealed class CacheOptions
{
    /// <summary>数据命名空间。Redis 必填，内存默认 local。建议包含环境、应用和业务契约版本。</summary>
    public string? Prefix { get; set; }

    /// <summary>最长寿命，默认 300 秒，最大 365 天。</summary>
    public int LifetimeSeconds { get; set; } = 300;

    /// <summary>空闲过期秒数，默认不滑动。</summary>
    public int? SlidingSeconds { get; set; }

    /// <summary>两个后端共用的 System.Text.Json 设置，仅通过代码配置。</summary>
    public JsonSerializerOptions Json { get; } = new();

    internal static CacheSettings Read(string backend, IConfigurationSection? section, Action<CacheOptions>? configure)
    {
        var options = new CacheOptions();
        if (section is not null)
        {
            if (section.Value is not null)
            {
                throw new ArgumentException("Cache 必须是配置节。", nameof(section));
            }
            foreach (var item in section.GetChildren())
            {
                switch (item.Key.ToLowerInvariant())
                {
                    case "cachetype":
                        if (!backend.Equals(item.Value, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new ArgumentException("Cache:CacheType 与注册的缓存后端不一致。", nameof(section));
                        }
                        break;
                    case "prefix":
                        options.Prefix = item.Value ?? "";
                        break;
                    case "lifetimeseconds":
                        options.LifetimeSeconds = Seconds(item.Value);
                        break;
                    case "slidingseconds":
                        options.SlidingSeconds = Seconds(item.Value);
                        break;
                    default:
                        throw new ArgumentException("未知的 Cache 配置。Redis 连接请由宿主单独传入。", nameof(section));
                }
            }
        }

        configure?.Invoke(options);
        var prefix = options.Prefix ?? (backend == "memory" ? "local" : "");
        if (prefix.Length is < 1 or > 128 || prefix.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
        {
            throw new ArgumentException("Cache:Prefix 需为 1 到 128 位 ASCII 字母、数字、点、短横线或下划线。");
        }
        var expiry = new CacheExpiration(TimeSpan.FromSeconds(options.LifetimeSeconds),
            options.SlidingSeconds is { } idle ? TimeSpan.FromSeconds(idle) : null);
        return new CacheSettings(backend, prefix, expiry.Validate(), new JsonSerializerOptions(options.Json));
    }

    private static int Seconds(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? seconds : throw new ArgumentException("Cache 有效期必须为正整数秒。");
}

internal sealed record CacheSettings(string Backend, string Prefix, CacheExpiration Expiration, JsonSerializerOptions Json);
