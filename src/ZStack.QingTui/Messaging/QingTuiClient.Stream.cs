using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ZStack.QingTui;

/// <summary>流式消息使用的占位消息 ID 和应用消息 ID。</summary>
public sealed record QingTuiStreamReceipt(string MessageId, string AppMessageId);

public sealed partial class QingTuiClient
{
    /// <summary>创建一次性占位消息，向单人或群聊通过同一连接发送文本增量，最后发送完整文本。</summary>
    public async Task<QingTuiStreamReceipt> SendTextStreamAsync(QingTuiRecipient recipient, string launchMessageId,
        long launchAccountId, IAsyncEnumerable<string> deltas, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(deltas);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(launchAccountId);
        QingTuiRecipient.CheckId(launchMessageId);
        if (recipient.Route is not ("single" or "channel"))
            throw new ArgumentException("流式文本仅支持单人和群聊。", nameof(recipient));

        using var activity = QingTuiTracing.Source.StartActivity("QingTui.Stream");
        try
        {
            var result = await StreamCoreAsync(recipient, launchMessageId, launchAccountId, deltas, cancellationToken);
            activity?.SetStatus(ActivityStatusCode.Ok);
            return result;
        }
        catch (Exception error)
        {
            QingTuiTracing.Fail(activity, error);
            throw;
        }
    }

    private async Task<QingTuiStreamReceipt> StreamCoreAsync(QingTuiRecipient recipient, string launchMessageId,
        long launchAccountId, IAsyncEnumerable<string> deltas, CancellationToken cancellationToken)
    {
        // 第一段就绪后才占用平台的 30 秒启动时限。
        cancellationToken.ThrowIfCancellationRequested();
        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var source = deltas.GetAsyncEnumerator(window.Token);
        if (!await source.MoveNextAsync() || !TextStreamContent.IsValidDelta(source.Current))
            throw new ArgumentException("请提供首段文本，每段 1 到 2000 个字符。", nameof(deltas));

        const string path = "/v1/message/text/stream/send/";
        var receipt = await RequestAsync("stream.placeholder", HttpMethod.Post, path + "placeholder", cancellationToken,
            static placeholder =>
            {
                var data = RequiredProperty(placeholder, "data");
                return new QingTuiStreamReceipt(RequiredString(data, "msgId"), RequiredString(data, "appMsgId"));
            },
            JsonBody(new
            {
                chatType = recipient.Route == "channel" ? "2" : "5",
                launchMsgId = launchMessageId,
                launchAccountId,
                toObjectId = recipient.Id
            }), auth: QingTuiAuth.Bearer, requireCode: true, useAlternateHost: true, recipient: recipient.Route);

        var content = new TextStreamContent(source, window, recipient, launchMessageId, launchAccountId, receipt);
        window.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            return await RequestAsync("stream.send", HttpMethod.Post, path + recipient.Route, window.Token,
                _ => content.Completed ? receipt : throw new QingTuiException(QingTuiFailure.Transport), content,
                auth: QingTuiAuth.Bearer, useAlternateHost: true, recipient: recipient.Route);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new QingTuiException(QingTuiFailure.Transport);
        }
    }

    private sealed class TextStreamContent : HttpContent
    {
        private readonly IAsyncEnumerator<string> _source;
        private readonly CancellationTokenSource _window;
        private readonly QingTuiRecipient _recipient;
        private readonly string _launchMessageId;
        private readonly string _accountId;
        private readonly QingTuiStreamReceipt _receipt;
        private readonly long _created = Stopwatch.GetTimestamp();
        private int _started;

        internal bool Completed { get; private set; }

        internal TextStreamContent(IAsyncEnumerator<string> source, CancellationTokenSource window,
            QingTuiRecipient recipient, string launchMessageId, long launchAccountId, QingTuiStreamReceipt receipt)
        {
            _source = source;
            _window = window;
            _recipient = recipient;
            _launchMessageId = launchMessageId;
            _accountId = launchAccountId.ToString(CultureInfo.InvariantCulture);
            _receipt = receipt;
            Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson");
        }

        internal static bool IsValidDelta(string? delta) => delta is { Length: > 0 and <= 2000 };

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, _window.Token);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context,
            CancellationToken cancellationToken)
        {
            // 拒绝传输层重放同一个占位符。
            if (Interlocked.Exchange(ref _started, 1) != 0)
                throw new QingTuiException(QingTuiFailure.Transport);

            using var registration = cancellationToken.Register(_window.Cancel);
            var token = _window.Token;
            var full = new StringBuilder();
            var interval = TimeSpan.FromMilliseconds(_recipient.Route == "channel" ? 200 : 100);
            while (true)
            {
                var delta = _source.Current;
                if (!IsValidDelta(delta) || full.Length + delta.Length > 10000)
                {
                    await WriteLineAsync(stream, 5, "", token);
                    return;
                }
                await WriteLineAsync(stream, 1, delta, token);
                if (full.Length == 0)
                    _window.CancelAfter(TimeSpan.FromMinutes(5) - Stopwatch.GetElapsedTime(_created));
                full.Append(delta);

                var sentAt = Stopwatch.GetTimestamp();
                bool more;
                try
                {
                    more = await _source.MoveNextAsync();
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    // 向平台发送固定的异常状态，不泄露生成器抛出的错误信息。
                    await Task.Delay(interval, token);
                    await WriteLineAsync(stream, 5, "", token);
                    return;
                }
                var pause = interval - Stopwatch.GetElapsedTime(sentAt);
                if (pause > TimeSpan.Zero)
                    await Task.Delay(pause, token);
                if (!more)
                    break;
            }
            await WriteLineAsync(stream, 2, full.ToString(), token);
            Completed = true;
        }

        private async Task WriteLineAsync(Stream stream, int status, string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var json = JsonSerializer.SerializeToUtf8Bytes(new
            {
                toUser = _recipient.Route == "single" ? _recipient.Id : null,
                channelId = _recipient.Route == "channel" ? _recipient.Id : null,
                status,
                placeholderMsgId = _receipt.MessageId,
                placeholderAppMsgId = _receipt.AppMessageId,
                launchMsgId = _launchMessageId,
                launchAccountId = _accountId,
                message
            }, WireOptions);
            await stream.WriteAsync(json, cancellationToken);
            await stream.WriteAsync("\n"u8.ToArray(), cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
    }
}
