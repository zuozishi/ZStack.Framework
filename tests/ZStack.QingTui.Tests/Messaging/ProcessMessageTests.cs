namespace ZStack.QingTui.Tests.Messaging;

public sealed class ProcessMessageTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static QingTuiProcessMessage Message => new("标题", "处理提醒", "https://app.example.org/approval");

    [Theory]
    [InlineData(QingTuiProcessProtocol.V1)]
    [InlineData(QingTuiProcessProtocol.Bearer)]
    public async Task SendAndCompleteUseSameProtocolAndPerson(QingTuiProcessProtocol protocol)
    {
        var bearer = protocol == QingTuiProcessProtocol.Bearer;
        using var server = new MessageServer(
            bearer ? """{"code":0,"data":{"msg_id":"todo"}}""" : """{"errcode":0,"data":{"msg_id":"todo"}}""",
            bearer ? """{"code":0}""" : """{"errcode":"0"}""");
        var target = QingTuiRecipient.Single("A");
        var receipts = await server.Client.SendProcessMessageAsync(target, Message, protocol, Token);
        var accepted = Assert.Single(receipts);
        Assert.Equal(QingTuiProcessStatus.Accepted, accepted.Status);
        Assert.Equal("todo", accepted.MessageId);
        await server.Client.MarkProcessCompleteAsync(accepted.MessageId!, accepted.OpenId, protocol, Token);

        Assert.All(server.Sent, sent =>
        {
            Assert.Equal(HttpMethod.Post, sent.Method);
            Assert.Equal(bearer ? "open.qingtui.cn" : "open.qingtui.com", sent.Uri.Host);
            Assert.Equal(bearer ? "Bearer opaque" : null, sent.Authorization);
            Assert.Equal(bearer ? "" : "?access_token=opaque", sent.Uri.Query);
        });
        var send = server.Sent[0];
        var complete = server.Sent[1];
        Assert.Equal(bearer ? "/message/send/process/single" : "/v1/message/process/send/single", send.Uri.AbsolutePath);
        Assert.Equal("A", send.Json.GetProperty("to_user").GetString());
        Assert.Equal(Message.Body, send.Json.GetProperty("message").GetProperty("body").GetString());
        Assert.Equal(bearer ? "/message/update/process/complete" : "/v1/message/process/complete", complete.Uri.AbsolutePath);
        Assert.Equal("todo", complete.Json.GetProperty("msg_id").GetString());
        Assert.Equal("A", complete.Json.GetProperty("open_id").GetString());
    }

    [Theory]
    [InlineData(QingTuiProcessProtocol.V1, 50)]
    [InlineData(QingTuiProcessProtocol.Bearer, 100)]
    public async Task ResolvesPartialResultsByOpenIdAndNeverResends(QingTuiProcessProtocol protocol, int count)
    {
        var bearer = protocol == QingTuiProcessProtocol.Bearer;
        using var server = new MessageServer(bearer
            ? """{"code":0,"data":{"send_result":[{"open_id":"id1"},{"open_id":"id0","msg_id":"todo"}]}}"""
            : """{"errcode":0,"data":[{"open_id":"id1","msg_id":null},{"open_id":"id0","msg_id":"todo"}]}""");
        var target = QingTuiRecipient.Many(Enumerable.Range(0, count).Select(i => $"id{i}"));
        var receipts = await server.Client.SendProcessMessageAsync(target, Message, protocol, Token);
        Assert.Equal(count, receipts.Count);
        Assert.Equal(new QingTuiProcessReceipt("id0", QingTuiProcessStatus.Accepted, "todo"), receipts[0]);
        Assert.Equal(bearer ? QingTuiProcessStatus.Failed : QingTuiProcessStatus.Unknown, receipts[1].Status);
        Assert.All(receipts.Skip(2), receipt => Assert.Equal(QingTuiProcessStatus.Unknown, receipt.Status));
        var sent = Assert.Single(server.Sent);
        Assert.Equal(bearer ? "/message/send/process/mass" : "/v1/message/process/send/mass", sent.Uri.AbsolutePath);
        Assert.Equal(count, sent.Json.GetProperty("to_users").GetArrayLength());
    }

    [Theory]
    [InlineData("""{"errcode":0,"data":[{"open_id":"unknown","msg_id":"todo"}]}""")]
    [InlineData("""{"errcode":0,"data":[{"open_id":"A","msg_id":"x"},{"open_id":"A","msg_id":"y"}]}""")]
    [InlineData("""{"errcode":0,"data":[{"open_id":"A","msg_id":true}]}""")]
    [InlineData("""{"code":0,"data":{"send_result":[]}}""")]
    [InlineData("""{"errcode":42403,"errmsg":"expired"}""")]
    public async Task UntrustedReceiptOrExpiredTokenDoesNotTriggerFallback(string response)
    {
        using var server = new MessageServer(response);
        await Assert.ThrowsAsync<QingTuiException>(() => server.Client.SendProcessMessageAsync(
            QingTuiRecipient.Many(["A"]), Message, QingTuiProcessProtocol.V1, Token));
        Assert.Equal(2, server.Calls);
    }

    [Fact]
    public async Task RejectsBroadcastChannelOversizedListInsecureLinkAndUnknownProtocol()
    {
        using var server = new MessageServer();
        var client = server.Client;
        var many = QingTuiRecipient.Many(Enumerable.Range(0, 51).Select(i => $"id{i}"));
        foreach (var target in new[] { many, QingTuiRecipient.AllFollowers(), QingTuiRecipient.Channel("group") })
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                client.SendProcessMessageAsync(target, Message, QingTuiProcessProtocol.V1, Token));
        }
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendProcessMessageAsync(many,
            Message with { Url = "http://app.example.org" }, QingTuiProcessProtocol.Bearer, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.MarkProcessCompleteAsync("msg", "user", (QingTuiProcessProtocol)80, Token));
        Assert.Equal(0, server.Calls);
    }
}
