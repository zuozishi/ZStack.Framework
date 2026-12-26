using System.Globalization;
using System.Text.Json;

namespace ZStack.QingTui.AspNetCore;

/// <summary>已通过签名、解密和应用归属检查的用户消息。</summary>
public sealed class QingTuiUserMessage
{
    internal QingTuiUserMessage(JsonElement body)
    {
        Data = body;
        AppId = body.RequireString("appid");
        DomainId = body.RequireString("domain_id");
        OpenId = body.RequireString("openid");
        Type = body.RequireString("msg_type");
        Content = Type == "text" ? body.RequireString("content") : body.OptionalString("content");
        Time = body.TryGetProperty("time", out _) ? body.RequireInteger("time") : null;
        var id = body.OptionalId("id");
        var alternate = body.OptionalId("msg_id");
        if (id is not null && alternate is not null && id != alternate)
        {
            throw new JsonException();
        }
        MessageId = id ?? alternate ?? throw new JsonException();
    }

    /// <summary>接收应用。</summary>
    public string AppId { get; }
    /// <summary>发送方企业。</summary>
    public string DomainId { get; }
    /// <summary>应用内用户标识。</summary>
    public string OpenId { get; }
    /// <summary>消息 ID。兼容 id 和 msg_id。</summary>
    public string MessageId { get; }
    /// <summary>平台消息类型。</summary>
    public string Type { get; }
    /// <summary>平台原始时间数值。单位由部署定义。</summary>
    public long? Time { get; }
    /// <summary>文本消息正文。</summary>
    public string? Content { get; }
    /// <summary>解密后的完整消息对象，仅供业务读取，请勿直接记录。</summary>
    public JsonElement Data { get; }
}

/// <summary>已通过授权和归属检查的智能助理事件。</summary>
public sealed class QingTuiAssistantEvent
{
    internal QingTuiAssistantEvent(JsonElement body)
    {
        if (body.RequireString("type") != "event_callback" ||
            !body.TryGetProperty("event", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException();
        }
        AppId = body.RequireString("app_id");
        DomainId = body.RequireString("domain_id");
        EventId = body.OptionalId("event_id") ?? throw new JsonException();
        EventTime = body.RequireInteger("event_time");
        Data = data;
        Type = data.RequireString("type");
        OpenId = data.OptionalString("open_id");
        AccountId = data.OptionalId("account_id");
        ChannelId = data.OptionalId("channel_id");
        ChannelType = data.OptionalString("channel_type");
        ChatType = data.OptionalString("chat_type");
        Text = data.OptionalString("text");
        Operator = data.OptionalString("operator");
        Accounts = data.TryGetProperty("accounts", out var accounts)
            ? accounts.EnumerateArray().Select(Payload.ReadId).ToArray()
            : [];
    }

    /// <summary>接收应用。</summary>
    public string AppId { get; }
    /// <summary>事件所属企业。</summary>
    public string DomainId { get; }
    /// <summary>事件唯一标识。</summary>
    public string EventId { get; }
    /// <summary>平台 event_time 数值。</summary>
    public long EventTime { get; }
    /// <summary>如 app_mention、message、member_joined_channel、member_left_channel。</summary>
    public string Type { get; }
    /// <summary>发送者在应用中的标识。</summary>
    public string? OpenId { get; }
    /// <summary>发送者账号。</summary>
    public string? AccountId { get; }
    /// <summary>群聊标识。</summary>
    public string? ChannelId { get; }
    /// <summary>群聊类型。</summary>
    public string? ChannelType { get; }
    /// <summary>会话类型。</summary>
    public string? ChatType { get; }
    /// <summary>提及或回复的文字。</summary>
    public string? Text { get; }
    /// <summary>群成员变动的操作人。自行进出群时可为空。</summary>
    public string? Operator { get; }
    /// <summary>加入或离开的账号列表。</summary>
    public IReadOnlyList<string> Accounts { get; }
    /// <summary>原始 event 对象，仅供业务读取，请勿直接记录。</summary>
    public JsonElement Data { get; }
}

internal static class Payload
{
    internal static JsonDocumentOptions Options => new() { AllowDuplicateProperties = false };

    internal static string? OptionalString(this JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.GetString() : null;

    internal static string RequireString(this JsonElement item, string name) =>
        item.OptionalString(name) is string value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new JsonException();

    internal static string? OptionalId(this JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? ReadId(value) : null;

    internal static string ReadId(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt64(out _))
        {
            return value.GetRawText();
        }
        return value.GetString() is string id && !string.IsNullOrWhiteSpace(id) ? id : throw new JsonException();
    }

    internal static long RequireInteger(this JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
        {
            throw new JsonException();
        }
        return value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
            : long.Parse(value.GetString() ?? "", NumberStyles.None, CultureInfo.InvariantCulture);
    }
}
