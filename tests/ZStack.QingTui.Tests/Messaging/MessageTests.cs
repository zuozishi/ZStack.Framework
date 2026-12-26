using System.Text.Json;

namespace ZStack.QingTui.Tests.Messaging;

public sealed class MessageTests
{
    private const string Success = """{"errcode":0,"data":"msg-1"}""";
    private const string Url = "https://app.example.org/path?a=1&b=2";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("text", "single")]
    [InlineData("text", "mass")]
    [InlineData("text", "service")]
    [InlineData("text", "channel")]
    [InlineData("image", "single")]
    [InlineData("image", "mass")]
    [InlineData("image", "service")]
    [InlineData("image", "channel")]
    [InlineData("file", "single")]
    [InlineData("file", "mass")]
    [InlineData("file", "service")]
    [InlineData("file", "channel")]
    [InlineData("news", "single")]
    [InlineData("news", "mass")]
    [InlineData("news", "service")]
    [InlineData("news", "channel")]
    [InlineData("textCard", "single")]
    [InlineData("textCard", "mass")]
    [InlineData("textCard", "channel")]
    [InlineData("keyValue", "single")]
    [InlineData("keyValue", "mass")]
    [InlineData("keyValue", "channel")]
    [InlineData("card", "single")]
    [InlineData("card", "mass")]
    [InlineData("card", "service")]
    [InlineData("card", "channel")]
    public async Task RoutesAndFieldsMatchMessageType(string type, string route)
    {
        using var server = new MessageServer(Success);
        var client = server.Client;
        string[] users = ["A", "B"];
        var target = route switch
        {
            "single" => QingTuiRecipient.Single("A"),
            "mass" => QingTuiRecipient.Many(users),
            "channel" => QingTuiRecipient.Channel("group"),
            "service" => QingTuiRecipient.AllFollowers(),
            _ => throw new InvalidOperationException()
        };
        users[0] = "changed";
        var id = await (type switch
        {
            "text" => client.SendTextMessageAsync(target, "hello\n你好", Token),
            "file" => client.SendFileMessageAsync(target, "media", Token),
            "image" => client.SendImageMessageAsync(target, "media", Token),
            "news" => client.SendNewsMessageAsync(target, [new("标题", Url, "摘要", "thumb")], Token),
            "textCard" => client.SendTextCardMessageAsync(target,
                new("标题", Url, [new("正文"), new("内容", QingTuiTextColor.Gray)], "详情"), Token),
            "keyValue" => client.SendKeyValueMessageAsync(target,
                new("标题", [new("名称", "值", QingTuiTextColor.Highlight)], new("说明"), Url, new("结束")), Token),
            "card" => client.SendCardMessageAsync(target, QingTuiCard.Create(QingTuiCardBlock.Section("标题")), Token),
            _ => throw new InvalidOperationException()
        });
        Assert.Equal("msg-1", id);
        var request = Assert.Single(server.Sent);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("application/json", request.MediaType);
        Assert.Null(request.Authorization);
        Assert.Equal($"https://open.qingtui.com/v1/message/{type}/send/{route}?access_token=opaque", request.Uri.AbsoluteUri);

        var body = request.Json;
        Assert.Equal(route == "service" ? 1 : 2, body.EnumerateObject().Count());
        if (route == "single")
            Assert.Equal("A", body.GetProperty("to_user").GetString());
        if (route == "channel")
            Assert.Equal("group", body.GetProperty("channel_id").GetString());
        if (route == "mass")
            Assert.Equal(["A", "B"], body.GetProperty("to_users").Deserialize<string[]>()!);

        var message = body.GetProperty("message");
        switch (type)
        {
            case "text":
                Assert.Equal("hello\n你好", message.GetProperty("content").GetString());
                break;
            case "image":
            case "file":
                Assert.Equal("media", message.GetProperty("media_id").GetString());
                break;
            case "textCard":
                Assert.Equal("详情", message.GetProperty("button_text").GetString());
                var rows = message.GetProperty("content_list");
                Assert.Equal("BLACK", rows[0].GetProperty("attr").GetProperty("color").GetString());
                Assert.Equal("GRAY", rows[1].GetProperty("attr").GetProperty("color").GetString());
                break;
            case "news":
                var article = message.GetProperty("article_list")[0];
                Assert.Equal("thumb", article.GetProperty("thumbMediaId").GetString());
                Assert.Equal(Url, article.GetProperty("url").GetString());
                break;
            case "keyValue":
                Assert.Equal("说明", message.GetProperty("sub_title").GetProperty("text").GetString());
                Assert.False(message.TryGetProperty("button_text", out _));
                Assert.Equal("HIGHLIGHT", message.GetProperty("content")[0].GetProperty("valueColor").GetString());
                Assert.Equal("结束", message.GetProperty("footer").GetProperty("text").GetString());
                break;
            case "card":
                var card = JsonSerializer.Deserialize<JsonElement>(message.GetProperty("content").GetString()!);
                Assert.Equal(1, card.GetProperty("ver").GetInt32());
                Assert.Equal("section", card.GetProperty("content").GetProperty("blocks")[0].GetProperty("name").GetString());
                break;
        }
    }

    [Fact]
    public async Task CardsPreserveInteractiveElementsAndRawJson()
    {
        using var server = new MessageServer(Success, Success);
        var card = QingTuiCard.Create(
            QingTuiCardBlock.Section("**标题**", QingTuiCardElement.Image(Url), markdown: true),
            QingTuiCardBlock.Divider(),
            QingTuiCardBlock.Section("时间", QingTuiCardElement.DateTimePicker("start", DateTimeOffset.UnixEpoch)),
            QingTuiCardBlock.Section("备注", QingTuiCardElement.Input("note", 2, "初始值")),
            QingTuiCardBlock.Actions(
                QingTuiCardElement.Dropdown("level", new Dictionary<string, string> { ["1"] = "高" }, "1"),
                QingTuiCardElement.Submit("send", "同意", "yes", wholeCard: true),
                QingTuiCardElement.IconLinks(QingTuiCardElement.Link("details", "详情", Url, Url))));
        var target = QingTuiRecipient.Single("A");
        await server.Client.SendCardMessageAsync(target, card, Token);
        await server.Client.SendCardMessageAsync(target, QingTuiCard.FromJson(card.Json), Token);
        Assert.All(server.Sent, entry => Assert.Equal(card.Json, entry.Json.GetProperty("message").GetProperty("content").GetString()));
        var blocks = JsonSerializer.Deserialize<JsonElement>(card.Json).GetProperty("content").GetProperty("blocks");
        Assert.Equal(1, blocks[0].GetProperty("text").GetProperty("type").GetInt32());
        Assert.Equal(0, blocks[2].GetProperty("extra").GetProperty("defaultValue").GetInt64());
        Assert.Equal(2, blocks[3].GetProperty("extra").GetProperty("line").GetInt32());
        var actions = blocks[4].GetProperty("actions");
        Assert.Equal("1", actions[0].GetProperty("options")[0].GetProperty("value").GetString());
        Assert.Equal(2, actions[1].GetProperty("action").GetProperty("actionType").GetInt32());
        Assert.Equal(Url, actions[2].GetProperty("links")[0].GetProperty("action").GetProperty("link").GetProperty("url").GetString());
    }

    [Fact]
    public async Task RejectsUnknownAudienceAndInvalidFieldsBeforeConnecting()
    {
        using var server = new MessageServer();
        Assert.Throws<ArgumentException>(() => QingTuiRecipient.Many([]));
        Assert.Throws<ArgumentException>(() => QingTuiRecipient.Many(["A", "A"]));
        Assert.Throws<ArgumentException>(() => QingTuiRecipient.Many(["A", " "]));
        Assert.Throws<ArgumentException>(() => QingTuiRecipient.Single("A,B"));
        Assert.Throws<ArgumentException>(() => QingTuiRecipient.Channel(" "));
        Assert.Throws<ArgumentException>(() => QingTuiRecipient.Many(Enumerable.Range(1, 101).Select(i => $"id-{i}")));
        Assert.Throws<ArgumentException>(() => QingTuiCard.FromJson("\"{\\\"content\\\":{}}\""));
        Assert.Throws<ArgumentException>(() => QingTuiCard.FromJson("""{"content":{"blocks":[]}}"""));
        Assert.Throws<ArgumentException>(() => QingTuiCardElement.IconLinks(QingTuiCardElement.Input("x")));

        var client = server.Client;
        var all = QingTuiRecipient.AllFollowers();
        var one = QingTuiRecipient.Single("A");
        var many = QingTuiRecipient.Many(Enumerable.Range(1, 51).Select(i => $"id-{i}"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendTextMessageAsync(many, "hello", Token));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendTextCardMessageAsync(all, new("x", Url, [new("x")]), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendKeyValueMessageAsync(all, new("x", [new("k", "v")]), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendNewsMessageAsync(one, [], Token));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendNewsMessageAsync(one, [new("x", Url, new string('y', 121), "m")], Token));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendTextCardMessageAsync(one, new("x", Url, [new("x")], "1234567"), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendKeyValueMessageAsync(one, new("x",
            Enumerable.Repeat(new QingTuiKeyValue("k", "v"), 7).ToArray()), Token));
        Assert.Equal(0, server.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacyRichMessagesRequireExplicitLegacyMethod(bool broadcast)
    {
        using var server = new MessageServer("""{"msg_id":"legacy"}""");
        var target = broadcast ? QingTuiRecipient.AllFollowers() : QingTuiRecipient.Many(["A"]);
        var content = JsonSerializer.SerializeToElement(new { text = "hello" });
        var id = await server.Client.SendLegacyRichMessageAsync(target, content, Token);
        Assert.Equal("legacy", id);
        var sent = Assert.Single(server.Sent);
        var route = broadcast ? "service" : "mass";
        Assert.Equal($"/v1/message/{route}/send", sent.Uri.AbsolutePath);
        Assert.Equal("richmsg", sent.Json.GetProperty("msgtype").GetString());
        Assert.Equal("hello", sent.Json.GetProperty("richMsg").GetProperty("text").GetString());
        Assert.Equal(!broadcast, sent.Json.TryGetProperty("touser", out _));
    }

    [Theory]
    [InlineData("""{"errcode":42001,"errmsg":"secret-demo"}""")]
    [InlineData("""{"errcode":0,"data":null}""")]
    [InlineData("""{"errcode":0,"data":{"msg_id":"secret-demo"}}""")]
    [InlineData("""{"data":"secret-demo"}""")]
    public async Task NoRetryOrSecretExposureOnFailure(string reply)
    {
        using var server = new MessageServer(reply);
        var ex = await Assert.ThrowsAsync<QingTuiException>(() =>
            server.Client.SendTextMessageAsync(QingTuiRecipient.Single("A"), "secret-demo", Token));
        Assert.DoesNotContain("secret-demo", ex.ToString());
        Assert.Equal(2, server.Calls);
    }
}
