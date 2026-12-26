using System.Globalization;
using System.Text;

namespace ZStack.Extensions;

/// <summary>顺序枚举与查询串拼接。</summary>
public static class EnumerableExtensions
{
    /// <summary>按输入顺序访问各项，索引从 0 开始。</summary>
    public static void ForEach<T>(this IEnumerable<T> source, Action<T, int> action)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(action);
        var index = -1;
        foreach (var item in source)
        {
            action(item, checked(++index));
        }
    }

    /// <summary>顺序等待每次回调完成。回调抛出异常或令牌取消时停止。</summary>
    public static Task ForEachAsync<T>(this IEnumerable<T> source, Func<T, int, Task> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return source.ForEachAsync((item, index, _) => action(item, index), cancellationToken);
    }

    /// <summary>顺序等待每次回调完成，将索引和取消令牌传入回调。取消后不再读取下一项。</summary>
    public static async Task ForEachAsync<T>(this IEnumerable<T> source, Func<T, int, CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();
        using var iterator = source.GetEnumerator();
        var index = -1;
        while (iterator.MoveNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await action(iterator.Current, checked(++index), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>按原顺序生成不带问号的查询串。保留重名参数，空值写为空串，默认转义键和值。</summary>
    public static string ToQueryString<T>(this IEnumerable<KeyValuePair<string, T>> source, bool urlEncode = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new StringBuilder();
        foreach (var (key, value) in source)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            if (result.Length > 0)
            {
                result.Append('&');
            }
            var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            result.Append(urlEncode ? Uri.EscapeDataString(key) : key)
                .Append('=')
                .Append(urlEncode ? Uri.EscapeDataString(text) : text);
        }
        return result.ToString();
    }
}
