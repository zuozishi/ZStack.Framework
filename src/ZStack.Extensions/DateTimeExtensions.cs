using System.Globalization;

namespace ZStack.Extensions;

/// <summary>公历日期解析与 Unix 时间戳换算。</summary>
public static class DateTimeExtensions
{
    private static readonly string[] CalendarFormats =
    [
        "yyyy", "yyyyMM", "yyyyMMdd", "yyyyMMddHH", "yyyyMMddHHmm", "yyyyMMddHHmmss",
        "yyyy-M-d", "yyyy-M-d HH:mm", "yyyy-M-d HH:mm:ss",
        "yyyy/M/d", "yyyy/M/d HH:mm", "yyyy/M/d HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"
    ];

    /// <summary>解析无时区的公历日期时间。失败返回指定值，未指定时返回 <see cref="DateTime.MinValue"/>。</summary>
    public static DateTime ParseToDateTime(this string? value, DateTime? defaultValue = null)
    {
        var text = value.AsSpan().Trim();
        // .NET 11 会将 24:00 进位到次日，而 .NET 10 拒绝该值。统一限定小时为 00 至 23。
        var separator = text.IndexOfAny('T', ' ');
        var hour = separator >= 0 ? separator + 1 : text.Length >= 10 && char.IsAsciiDigit(text[4]) ? 8 : -1;
        if (hour >= 0 && text[hour..].StartsWith("24", StringComparison.Ordinal))
        {
            return defaultValue.GetValueOrDefault();
        }
        return DateTime.TryParseExact(text, CalendarFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : defaultValue.GetValueOrDefault();
    }

    /// <summary>返回向下取整的 Unix 秒。仅 Kind 为 Unspecified 时必须传入来源时区。</summary>
    public static long ToTimestampSeconds(this DateTime dateTime, TimeZoneInfo? sourceTimeZone = null)
        => ToInstant(dateTime, sourceTimeZone).ToUnixTimeSeconds();

    /// <summary>返回向下取整的 Unix 毫秒。仅 Kind 为 Unspecified 时必须传入来源时区。</summary>
    public static long ToTimestampMilliseconds(this DateTime dateTime, TimeZoneInfo? sourceTimeZone = null)
        => ToInstant(dateTime, sourceTimeZone).ToUnixTimeMilliseconds();

    private static DateTimeOffset ToInstant(DateTime dateTime, TimeZoneInfo? sourceTimeZone)
    {
        if (dateTime.Kind != DateTimeKind.Unspecified && sourceTimeZone is not null)
        {
            throw new ArgumentException("只有未指定 Kind 的日期时间才可附加来源时区。", nameof(sourceTimeZone));
        }
        if (dateTime.Kind == DateTimeKind.Utc)
        {
            return new DateTimeOffset(dateTime);
        }
        if (dateTime.Kind == DateTimeKind.Local)
        {
            sourceTimeZone = TimeZoneInfo.Local;
        }
        ArgumentNullException.ThrowIfNull(sourceTimeZone);

        // 保留原始钟面值，避免隐式换算到机器时区或在日期上下界静默截断。
        var local = DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified);
        if (sourceTimeZone.IsInvalidTime(local) || sourceTimeZone.IsAmbiguousTime(local))
        {
            throw new ArgumentException("该时刻不存在或对应多个偏移量，请核对后使用 DateTimeOffset。", nameof(dateTime));
        }
        return new DateTimeOffset(local, sourceTimeZone.GetUtcOffset(local));
    }
}
