using System.Globalization;

namespace ZStack.Extensions;

/// <summary>默认使用固定区域格式的数值解析与文件大小显示。</summary>
public static class NumberExtensions
{
    private static readonly string[] SizeUnits = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];

    /// <summary>按十进制整数格式解析，空值、格式错误或溢出返回指定值。</summary>
    public static long ToLongOrDefault(this string? value, long defaultValue = 0, IFormatProvider? provider = null)
        => long.TryParse(value, NumberStyles.Integer, provider ?? CultureInfo.InvariantCulture, out var result)
            ? result : defaultValue;

    /// <summary>允许小数与指数，不接受分组符、NaN 或无穷大。解析失败返回指定值。</summary>
    public static double ParseToDouble(this string? value, double defaultValue = 0, IFormatProvider? provider = null)
        => double.TryParse(value, NumberStyles.Float, provider ?? CultureInfo.InvariantCulture, out var result)
            && double.IsFinite(result) ? result : defaultValue;

    /// <summary>按 1024 进制显示非负字节数，最多保留两位小数，中点舍入到偶数。</summary>
    public static string GetFriendlySize(this long size, IFormatProvider? provider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        decimal amount = size;
        var unit = 0;
        while (decimal.Round(amount, 2, MidpointRounding.ToEven) >= 1024)
        {
            amount /= 1024;
            unit++;
        }
        return decimal.Round(amount, 2, MidpointRounding.ToEven)
            .ToString("0.##", provider ?? CultureInfo.InvariantCulture) + " " + SizeUnits[unit];
    }
}
