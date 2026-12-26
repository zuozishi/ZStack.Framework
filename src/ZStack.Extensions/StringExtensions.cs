using System.Globalization;
using System.Net.Mail;

namespace ZStack.Extensions;

/// <summary>常见输入格式检查。不会核实真实身份、号段归属或邮箱可达性。</summary>
public static class StringExtensions
{
    /// <summary>检查 11 位 ASCII 数字，前两位为 13 至 19。</summary>
    public static bool IsValidMobile(this string? value)
        => value is { Length: 11 } && value[0] == '1' && value[1] is >= '3' and <= '9'
            && !value.AsSpan(2).ContainsAnyExceptInRange('0', '9');

    /// <summary>检查单个裸邮箱地址，要求带点的域名，不允许显示名或空白。</summary>
    public static bool IsValidEmail(this string? value)
        => value is { Length: > 0 and <= 254 } && !value.Any(char.IsWhiteSpace)
            && MailAddress.TryCreate(value, out var address) && address.Address == value
            && address.Host.Contains('.') && !address.Host.EndsWith('.')
            && Uri.CheckHostName(address.Host) == UriHostNameType.Dns;

    /// <summary>检查 18 位居民身份证号码的字符、出生日期与校验位，不查询行政区划。</summary>
    public static bool IsValidIdCard(this string? value)
    {
        if (value is not { Length: 18 } || value.AsSpan(0, 17).ContainsAnyExceptInRange('0', '9')
            || !DateOnly.TryParseExact(value.AsSpan(6, 8), "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
        {
            return false;
        }

        ReadOnlySpan<int> weights = [7, 9, 10, 5, 8, 4, 2, 1, 6, 3, 7, 9, 10, 5, 8, 4, 2];
        var sum = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            sum += (value[i] - '0') * weights[i];
        }
        return char.ToUpperInvariant(value[17]) == "10X98765432"[sum % 11];
    }
}
