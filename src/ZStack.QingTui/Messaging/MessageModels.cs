namespace ZStack.QingTui;

/// <summary>文本卡片和键值消息支持的颜色。</summary>
public enum QingTuiTextColor
{
    /// <summary>黑色。</summary>
    Black,
    /// <summary>灰色。</summary>
    Gray,
    /// <summary>高亮。</summary>
    Highlight
}

/// <summary>一段文本及其可选颜色。</summary>
public sealed record QingTuiText(string Text, QingTuiTextColor? Color = null);

/// <summary>文本卡片，按顺序显示正文内容。</summary>
public sealed record QingTuiTextCard(
    string Title, string Url, IReadOnlyList<QingTuiText> Content, string? ButtonText = null);

/// <summary>图文消息中的一篇文章。缩略图使用上传后取得的媒体 ID。</summary>
public sealed record QingTuiNewsArticle(string Title, string Url, string Content, string ThumbMediaId);

/// <summary>键值消息中的一行。左侧栏目名可以省略。</summary>
public sealed record QingTuiKeyValue(string? Key, string Value, QingTuiTextColor? ValueColor = null);

/// <summary>包含一至六行键值对的消息。</summary>
public sealed record QingTuiKeyValueMessage(
    string Title, IReadOnlyList<QingTuiKeyValue> Content, QingTuiText? SubTitle = null, string? Url = null,
    QingTuiText? Footer = null, string? ButtonText = null);

internal static class MessageFields
{
    internal static string Text(string value, int max = int.MaxValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > max)
        {
            throw new ArgumentException($"消息字段最多 {max} 个字符。", nameof(value));
        }
        return value;
    }

    internal static string Url(string url, bool requireHttps = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 ||
            (uri.Scheme != Uri.UriSchemeHttps && (requireHttps || uri.Scheme != Uri.UriSchemeHttp)))
        {
            throw new ArgumentException(requireHttps ? "请输入 HTTPS 链接。" : "请输入 HTTP 或 HTTPS 链接。", nameof(url));
        }
        return url;
    }

    internal static string? Color(QingTuiTextColor? color) => color switch
    {
        null => null,
        QingTuiTextColor.Black => "BLACK",
        QingTuiTextColor.Gray => "GRAY",
        QingTuiTextColor.Highlight => "HIGHLIGHT",
        _ => throw new ArgumentOutOfRangeException(nameof(color))
    };

    internal static object? Caption(QingTuiText? caption) => caption is null
        ? null
        : new { text = Text(caption.Text), color = Color(caption.Color) };
}
