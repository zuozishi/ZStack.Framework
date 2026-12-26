using System.Text.Json;

namespace ZStack.Serialization.Json;

/// <summary>Unix 时间戳使用的单位。每个 JSON 契约只使用一种单位。</summary>
public enum UnixTimeUnit
{
    /// <summary>从 UTC 纪元起的整秒数。</summary>
    Seconds,

    /// <summary>从 UTC 纪元起的整毫秒数。</summary>
    Milliseconds
}

/// <summary>当前序列化器的时间选项。默认保留 System.Text.Json 已有的时间行为。</summary>
public sealed class ZStackJsonOptions
{
    /// <summary>日期时间字符串格式，按固定区域性读写完整日期。与 UnixTimeUnit 互斥。</summary>
    public string? DateTimeFormat { get; set; }

    /// <summary>按指定单位读写 Unix 时间戳。与 DateTimeFormat 互斥。</summary>
    public UnixTimeUnit? UnixTimeUnit { get; set; }

    /// <summary>将 Kind 为 Unspecified 的 DateTime 写成时间点时使用的来源时区。默认拒绝此类值。</summary>
    public TimeZoneInfo? UnspecifiedTimeZone { get; set; }

    /// <summary>立即校验并固定时间设置。返回的操作可应用于多份独立的 JSON 选项。</summary>
    public Action<JsonSerializerOptions> CreateConfigurator()
    {
        var converter = (DateTimeFormat, UnixTimeUnit) switch
        {
            ({ } format, null) => new JsonTimeConverter(format, UnspecifiedTimeZone),
            (null, { } unit) => new JsonTimeConverter(unit, UnspecifiedTimeZone),
            (null, null) when UnspecifiedTimeZone is null => null,
            (null, null) => throw new ArgumentException("请先选择时间格式或 Unix 时间单位。", nameof(UnspecifiedTimeZone)),
            _ => throw new ArgumentException("DateTimeFormat 和 UnixTimeUnit 只能选择一项。")
        };

        return options =>
        {
            ArgumentNullException.ThrowIfNull(options);
            if (converter is null)
            {
                return;
            }

            var existing = options.Converters.OfType<JsonTimeConverter>().SingleOrDefault();
            if (existing is null)
            {
                options.Converters.Add(converter);
            }
            else if (existing.UnixTimeUnit != converter.UnixTimeUnit ||
                existing.DateTimeFormat != converter.DateTimeFormat ||
                !Equals(existing.UnspecifiedTimeZone, converter.UnspecifiedTimeZone))
            {
                throw new InvalidOperationException("同一份 JSON 选项不能注册不同的时间转换规则。");
            }
        };
    }
}

/// <summary>在调用方提供的 JSON 选项上启用时间转换。</summary>
public static class JsonSerializerOptionsExtensions
{
    /// <summary>校验后将时间转换器追加到当前选项，保留已有转换器的优先级。重复应用同一配置只注册一次。</summary>
    public static JsonSerializerOptions UseZStackJson(this JsonSerializerOptions options,
        Action<ZStackJsonOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var settings = new ZStackJsonOptions();
        configure?.Invoke(settings);
        settings.CreateConfigurator().Invoke(options);
        return options;
    }
}
