namespace ZStack.QingTui;

/// <summary>消息的接收范围。指定名单不会自动扩大为全部关注者。</summary>
public sealed class QingTuiRecipient
{
    private QingTuiRecipient(string route, string? id = null, string[]? openIds = null)
    {
        Route = route;
        Id = id;
        OpenIds = openIds;
    }

    internal string Route { get; }
    internal string? Id { get; }
    internal string[]? OpenIds { get; }

    /// <summary>发送给当前应用的单个关注者。</summary>
    public static QingTuiRecipient Single(string openId) => new("single", CheckId(openId));

    /// <summary>发送给明确指定的关注者。普通消息和 V1 待办最多 50 人，Bearer 待办最多 100 人。</summary>
    public static QingTuiRecipient Many(IEnumerable<string> openIds)
    {
        ArgumentNullException.ThrowIfNull(openIds);
        var ids = openIds.Take(101).Select(CheckId).ToArray();
        if (ids.Length is 0 or > 100 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
        {
            throw new ArgumentException("请提供 1 到 100 个不重复的 OpenID。", nameof(openIds));
        }
        return new("mass", openIds: ids);
    }

    /// <summary>向应用的所有关注者广播。发送前请确认接收范围。</summary>
    public static QingTuiRecipient AllFollowers() => new("service");

    /// <summary>向指定群聊发送。</summary>
    public static QingTuiRecipient Channel(string channelId) => new("channel", CheckId(channelId));

    internal static string CheckId(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == ','))
        {
            throw new ArgumentException("标识符中不能包含空白、控制字符或逗号。", nameof(id));
        }
        return id;
    }

    internal HttpContent Envelope(object message, int limit = 50)
    {
        if (OpenIds?.Length > limit)
        {
            throw new ArgumentException($"此接口单次发送最多 {limit} 人。", nameof(OpenIds));
        }
        return Route switch
        {
            "single" => QingTuiClient.JsonBody(new { to_user = Id, message }),
            "mass" => QingTuiClient.JsonBody(new { to_users = OpenIds, message }),
            "channel" => QingTuiClient.JsonBody(new { channel_id = Id, message }),
            "service" => QingTuiClient.JsonBody(new { message }),
            _ => throw new InvalidOperationException("未知的消息接收范围。")
        };
    }
}
