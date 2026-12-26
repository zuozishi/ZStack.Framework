using System.Text.Json;

namespace ZStack.QingTui;

public sealed partial class QingTuiClient
{
    /// <summary>发送文字并返回消息 ID。</summary>
    public Task<string> SendTextMessageAsync(QingTuiRecipient recipient, string content,
        CancellationToken cancellationToken = default)
        => SendMessageAsync(recipient, "text", new { content = MessageFields.Text(content) }, cancellationToken);

    /// <summary>发送已上传的图片并返回消息 ID。</summary>
    public Task<string> SendImageMessageAsync(QingTuiRecipient recipient, string mediaId,
        CancellationToken cancellationToken = default)
        => SendMessageAsync(recipient, "image", new { media_id = QingTuiRecipient.CheckId(mediaId) }, cancellationToken);

    /// <summary>发送已上传的文件并返回消息 ID。</summary>
    public Task<string> SendFileMessageAsync(QingTuiRecipient recipient, string mediaId,
        CancellationToken cancellationToken = default)
        => SendMessageAsync(recipient, "file", new { media_id = QingTuiRecipient.CheckId(mediaId) }, cancellationToken);

    /// <summary>向个人、指定名单或群聊发送文本卡片并返回消息 ID。</summary>
    public Task<string> SendTextCardMessageAsync(QingTuiRecipient recipient, QingTuiTextCard card,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.Content is not { Count: > 0 })
        {
            throw new ArgumentException("请提供文本卡片正文。", nameof(card));
        }
        return SendMessageAsync(recipient, "textCard", new
        {
            title = MessageFields.Text(card.Title, 45),
            url = MessageFields.Url(card.Url),
            button_text = card.ButtonText is null ? null : MessageFields.Text(card.ButtonText, 6),
            content_list = card.Content.Select(line =>
            {
                ArgumentNullException.ThrowIfNull(line);
                return new
                {
                    text = MessageFields.Text(line.Text, 200),
                    attr = new { color = MessageFields.Color(line.Color ?? QingTuiTextColor.Black) }
                };
            }).ToArray()
        }, cancellationToken);
    }

    /// <summary>发送图文消息并返回消息 ID。</summary>
    public Task<string> SendNewsMessageAsync(QingTuiRecipient recipient, IReadOnlyList<QingTuiNewsArticle> articles,
        CancellationToken cancellationToken = default)
    {
        if (articles is not { Count: > 0 })
        {
            throw new ArgumentException("请至少提供一篇文章。", nameof(articles));
        }
        var list = articles.Select(article =>
        {
            ArgumentNullException.ThrowIfNull(article);
            return new
            {
                title = MessageFields.Text(article.Title, 45),
                url = MessageFields.Url(article.Url),
                content = MessageFields.Text(article.Content, 120),
                thumbMediaId = QingTuiRecipient.CheckId(article.ThumbMediaId)
            };
        }).ToArray();
        return SendMessageAsync(recipient, "news", new { article_list = list }, cancellationToken);
    }

    /// <summary>向个人、指定名单或群聊发送键值消息并返回消息 ID。</summary>
    public Task<string> SendKeyValueMessageAsync(QingTuiRecipient recipient, QingTuiKeyValueMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Content is not { Count: >= 1 and <= 6 })
        {
            throw new ArgumentException("请提供一至六行键值对。", nameof(message));
        }
        return SendMessageAsync(recipient, "keyValue", new
        {
            title = MessageFields.Text(message.Title, 45),
            sub_title = MessageFields.Caption(message.SubTitle),
            url = message.Url is null ? null : MessageFields.Url(message.Url),
            content = message.Content.Select(row =>
            {
                ArgumentNullException.ThrowIfNull(row);
                return new
                {
                    key = row.Key is null ? null : MessageFields.Text(row.Key, 8),
                    value = MessageFields.Text(row.Value, 45),
                    valueColor = MessageFields.Color(row.ValueColor)
                };
            }).ToArray(),
            footer = MessageFields.Caption(message.Footer),
            button_text = message.ButtonText is null ? null : MessageFields.Text(message.ButtonText, 6)
        }, cancellationToken);
    }

    /// <summary>发送通用卡片并返回消息 ID。</summary>
    public Task<string> SendCardMessageAsync(QingTuiRecipient recipient, QingTuiCard card,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        return SendMessageAsync(recipient, "card", new { content = card.Json }, cancellationToken);
    }

    private async Task<string> SendMessageAsync(QingTuiRecipient recipient, string type, object message,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        if (recipient.Route == "service" && type is "textCard" or "keyValue")
        {
            throw new ArgumentException("此消息类型不支持向全部关注者发送。", nameof(recipient));
        }

        return await RequestAsync("message.send", HttpMethod.Post, $"/v1/message/{type}/send/{recipient.Route}",
            cancellationToken, static result => RequiredString(result, "data"), recipient.Envelope(message),
            requireCode: true, messageType: type, recipient: recipient.Route);
    }

    /// <summary>显式调用历史富文本接口，仅用于已确认兼容的部署。仅支持指定名单和全部关注者。</summary>
    public async Task<string> SendLegacyRichMessageAsync(QingTuiRecipient recipient, JsonElement richMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        if (richMessage.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("请提供富文本 JSON 对象。", nameof(richMessage));
        }
        var content = recipient.Route switch
        {
            "service" => JsonBody(new { msgtype = "richmsg", richMsg = richMessage }),
            "mass" when recipient.OpenIds!.Length <= 50 => JsonBody(new
            {
                touser = recipient.OpenIds,
                msgtype = "richmsg",
                richMsg = richMessage
            }),
            _ => throw new ArgumentException("历史富文本仅支持全部关注者或不超过 50 人的名单。", nameof(recipient))
        };
        return await RequestAsync("message.send", HttpMethod.Post, $"/v1/message/{recipient.Route}/send",
            cancellationToken, static result => RequiredString(result, "msg_id"), content,
            messageType: "richmsg", recipient: recipient.Route);
    }
}
