using System.Text.Json;

namespace ZStack.QingTui;

/// <summary>待办协议必须与目标部署一致。发送和完成均使用同一个协议。</summary>
public enum QingTuiProcessProtocol
{
    /// <summary>使用主机地址和 access_token 查询参数，名单最多 50 人。</summary>
    V1,
    /// <summary>使用备用地址和 Bearer 请求头，名单最多 100 人。</summary>
    Bearer
}

/// <summary>待办标题、正文与处理页面。</summary>
public sealed record QingTuiProcessMessage(string Title, string Body, string Url);

/// <summary>单个收件人的待办投递状态。</summary>
public enum QingTuiProcessStatus
{
    /// <summary>未收到此人的有效回执。重发前必须核对平台状态。</summary>
    Unknown,
    /// <summary>平台已返回该用户的消息 ID。</summary>
    Accepted,
    /// <summary>平台报告此人发送失败。</summary>
    Failed
}

/// <summary>保留原收件人的 OpenID、投递状态和处理待办所需的消息 ID。</summary>
public sealed record QingTuiProcessReceipt(string OpenId, QingTuiProcessStatus Status, string? MessageId);

public sealed partial class QingTuiClient
{
    /// <summary>单发或向指定名单发送待办。按请求顺序返回逐人状态，未返回的收件人标为未知。</summary>
    public async Task<IReadOnlyList<QingTuiProcessReceipt>> SendProcessMessageAsync(
        QingTuiRecipient recipient, QingTuiProcessMessage message, QingTuiProcessProtocol protocol,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(message);
        if (recipient.Route is not ("single" or "mass"))
        {
            throw new ArgumentException("待办只支持单人和指定名单。", nameof(recipient));
        }
        var bearer = UsesBearer(protocol);
        var prefix = bearer ? "/message/send/process/" : "/v1/message/process/send/";
        var payload = recipient.Envelope(new
        {
            title = MessageFields.Text(message.Title),
            body = MessageFields.Text(message.Body),
            url = MessageFields.Url(message.Url, requireHttps: bearer)
        }, bearer ? 100 : 50);
        return await RequestAsync("process.send", HttpMethod.Post, prefix + recipient.Route, cancellationToken,
            response => ReadReceipts(response, recipient, bearer), payload,
            auth: bearer ? QingTuiAuth.Bearer : QingTuiAuth.Query, requireCode: true, useAlternateHost: bearer,
            recipient: recipient.Route);
    }

    private static IReadOnlyList<QingTuiProcessReceipt> ReadReceipts(JsonElement response,
        QingTuiRecipient recipient, bool bearer)
    {
        var data = RequiredProperty(response, "data");
        if (recipient.OpenIds is not { } ids)
        {
            return [new(recipient.Id!, QingTuiProcessStatus.Accepted, RequiredString(data, "msg_id"))];
        }

        var items = bearer ? RequiredProperty(data, "send_result") : data;
        if (items.ValueKind != JsonValueKind.Array)
        {
            throw InvalidResponse();
        }

        var results = new Dictionary<string, QingTuiProcessReceipt>(StringComparer.Ordinal);
        foreach (var item in items.EnumerateArray())
        {
            var id = RequiredString(item, "open_id");
            if (!ids.Contains(id, StringComparer.Ordinal) || results.ContainsKey(id))
            {
                throw InvalidResponse();
            }
            if (item.TryGetProperty("msg_id", out var field) &&
                field.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
            {
                throw InvalidResponse();
            }
            var messageId = field.ValueKind == JsonValueKind.String ? field.GetString() : null;
            if (string.IsNullOrWhiteSpace(messageId))
            {
                // Bearer 专题明确以缺失的 msg_id 标识部分失败。V1 没有相同约定。
                results[id] = new(id, bearer ? QingTuiProcessStatus.Failed : QingTuiProcessStatus.Unknown, null);
            }
            else
            {
                results[id] = new(id, QingTuiProcessStatus.Accepted, messageId);
            }
        }
        return ids.Select(id => results.GetValueOrDefault(id) ?? new(id, QingTuiProcessStatus.Unknown, null)).ToArray();
    }

    /// <summary>将指定用户的待办置为已处理。使用发送时保存的消息 ID、OpenID 和协议。</summary>
    public async Task MarkProcessCompleteAsync(string messageId, string openId, QingTuiProcessProtocol protocol,
        CancellationToken cancellationToken = default)
    {
        var bearer = UsesBearer(protocol);
        var path = bearer ? "/message/update/process/complete" : "/v1/message/process/complete";
        await RequestAsync("process.complete", HttpMethod.Post, path, cancellationToken, static _ => true,
            JsonBody(new { msg_id = QingTuiRecipient.CheckId(messageId), open_id = QingTuiRecipient.CheckId(openId) }),
            auth: bearer ? QingTuiAuth.Bearer : QingTuiAuth.Query, requireCode: true, useAlternateHost: bearer);
    }

    private static bool UsesBearer(QingTuiProcessProtocol protocol) => protocol switch
    {
        QingTuiProcessProtocol.V1 => false,
        QingTuiProcessProtocol.Bearer => true,
        _ => throw new ArgumentOutOfRangeException(nameof(protocol))
    };
}
