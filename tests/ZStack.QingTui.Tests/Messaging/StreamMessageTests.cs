using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace ZStack.QingTui.Tests.Messaging;

public sealed class StreamMessageTests
{
    private const string Placeholder = """{"errcode":0,"data":{"msgId":"p-1","appMsgId":"p-2"}}""";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async IAsyncEnumerable<string> Parts(params string[] parts)
    {
        foreach (var part in parts)
        {
            await Task.Yield();
            yield return part;
        }
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, """{"errcode":0}""")]
    public async Task WritesIncrementalFramesThenFullBodyOverOneConnection(bool group, string response)
    {
        using var sink = new MemoryStream();
        var firstWasSent = false;
        async IAsyncEnumerable<string> Produce()
        {
            yield return "a\n";
            await Task.Yield();
            firstWasSent = sink.Length > 0;
            yield return "你好";
        }
        using var server = new MessageServer(Placeholder, response)
        {
            Capture = async (content, token) =>
            {
                if (content.Headers.ContentType?.MediaType != "application/x-ndjson")
                    return await content.ReadAsStringAsync(token);
                await content.CopyToAsync(sink, token);
                return Encoding.UTF8.GetString(sink.ToArray());
            }
        };
        var target = group ? QingTuiRecipient.Channel("group") : QingTuiRecipient.Single("A");
        var receipt = await server.Client.SendTextStreamAsync(target, "launch", 10086, Produce(), Token);
        Assert.True(firstWasSent);
        Assert.Equal(new QingTuiStreamReceipt("p-1", "p-2"), receipt);
        Assert.Equal(2, server.Sent.Count);
        Assert.All(server.Sent, request =>
        {
            Assert.Equal("open.qingtui.cn", request.Uri.Host);
            Assert.Equal("Bearer opaque", request.Authorization);
            Assert.Empty(request.Uri.Query);
        });
        var create = server.Sent[0];
        Assert.Equal("/v1/message/text/stream/send/placeholder", create.Uri.AbsolutePath);
        Assert.Equal(group ? "2" : "5", create.Json.GetProperty("chatType").GetString());
        Assert.Equal(group ? "group" : "A", create.Json.GetProperty("toObjectId").GetString());
        Assert.Equal(10086L, create.Json.GetProperty("launchAccountId").GetInt64());
        var sent = server.Sent[1];
        Assert.Equal("/v1/message/text/stream/send/" + (group ? "channel" : "single"), sent.Uri.AbsolutePath);
        Assert.Equal(HttpVersion.Version11, sent.Version);
        Assert.True(sent.Chunked);
        Assert.Equal("application/x-ndjson", sent.MediaType);
        Assert.EndsWith("\n", sent.Body);
        var lines = sent.Body.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Assert.Equal([1, 1, 2], lines.Select(line => line.GetProperty("status").GetInt32()));
        Assert.Equal(["a\n", "你好", "a\n你好"], lines.Select(line => line.GetProperty("message").GetString()));
        Assert.All(lines, line =>
        {
            Assert.Equal("launch", line.GetProperty("launchMsgId").GetString());
            Assert.Equal("10086", line.GetProperty("launchAccountId").GetString());
            Assert.Equal("p-1", line.GetProperty("placeholderMsgId").GetString());
            Assert.Equal("p-2", line.GetProperty("placeholderAppMsgId").GetString());
            Assert.Equal(group ? "group" : "A", line.GetProperty(group ? "channelId" : "toUser").GetString());
            Assert.False(line.TryGetProperty(group ? "toUser" : "channelId", out _));
        });
    }

    [Fact]
    public async Task CancellationStopsProducerAndDoesNotResend()
    {
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = false;
        async IAsyncEnumerable<string> Produce([EnumeratorCancellation] CancellationToken token = default)
        {
            try
            {
                yield return "first";
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally
            {
                disposed = true;
            }
        }

        using var server = new MessageServer(Placeholder, "");
        var sending = server.Client.SendTextStreamAsync(QingTuiRecipient.Single("user"), "ask", 9, Produce(Token), cancelled.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        Assert.True(disposed);
        Assert.Equal(3, server.Calls);
    }

    [Fact]
    public async Task ProducerFailureSendsOnlyGenericErrorStatus()
    {
        async IAsyncEnumerable<string> Broken()
        {
            yield return "partial";
            await Task.Yield();
            throw new InvalidOperationException("sensitive text");
        }
        using var server = new MessageServer(Placeholder, "");
        var error = await Assert.ThrowsAsync<QingTuiException>(() =>
            server.Client.SendTextStreamAsync(QingTuiRecipient.Single("A"), "ask", 123, Broken(), Token));
        Assert.DoesNotContain("sensitive text", error.ToString());
        Assert.DoesNotContain("sensitive text", server.Sent[1].Body);
        Assert.Contains("\"status\":5", server.Sent[1].Body);
        Assert.DoesNotContain("\"status\":2", server.Sent[1].Body);
    }

    [Fact]
    public async Task InvalidSourceOrRecipientDoesNotAllocatePlaceholder()
    {
        using var server = new MessageServer();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            server.Client.SendTextStreamAsync(QingTuiRecipient.Many(["A"]), "ask", 123, Parts("x"), Token));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            server.Client.SendTextStreamAsync(QingTuiRecipient.Single("A"), "ask", 123, Parts(), Token));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            server.Client.SendTextStreamAsync(QingTuiRecipient.Single("A"), "ask", 123, Parts(new string('x', 2001)), Token));
        Assert.Equal(0, server.Calls);
    }

    [Fact]
    public async Task InvalidPlaceholderPreventsSecondPost()
    {
        using var server = new MessageServer("""{"errcode":0,"data":{"msgId":"p-1"}}""");
        await Assert.ThrowsAsync<QingTuiException>(() =>
            server.Client.SendTextStreamAsync(QingTuiRecipient.Single("A"), "ask", 123, Parts("x"), Token));
        Assert.Single(server.Sent);
    }
}
