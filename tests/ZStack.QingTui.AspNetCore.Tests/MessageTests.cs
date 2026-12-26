using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using static ZStack.QingTui.AspNetCore.Tests.WebhookFixture;

namespace ZStack.QingTui.AspNetCore.Tests;

public sealed class MessageTests
{
    [Fact]
    public async Task Default_host_has_no_callback_mappings()
    {
        await using var app = Build();
        using var client = await StartAsync(app);
        using var check = await client.GetAsync(MessagePath, Token);
        Assert.Equal(HttpStatusCode.NotFound, check.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync(client, EventPath, Challenge));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Signed_echo_round_trips_exact_utf8_and_url_escaping(bool base64)
    {
        await using var app = Build();
        app.MapZStackQingTuiMessages(MessagePath, MessageOptions(), Done);
        using var client = await StartAsync(app);
        const string expected = "中文/a?b=1+%26";
        var url = Url(Encrypt(expected), true, base64: base64, time: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString());
        using var response = await client.GetAsync(url, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(expected, await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task Signed_message_cannot_be_echoed_as_a_challenge()
    {
        await using var app = Build();
        app.MapZStackQingTuiMessages(MessagePath, MessageOptions(), Done);
        using var client = await StartAsync(app);
        using var response = await client.GetAsync(Url(Encrypt("  " + Message), true), Token);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
    }

    [Fact]
    public async Task Tampered_stale_ambiguous_or_missing_signature_never_reaches_decrypt()
    {
        var codec = new TestCodec();
        await using var app = Build();
        app.MapZStackQingTuiMessages(MessagePath, MessageOptions(codec), Done);
        using var client = await StartAsync(app);
        var cipher = Encrypt(Message);
        var url = Url(cipher);
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(client, url, cipher + "x"));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(client, Url(cipher, token: "wrong"), cipher));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(client, url + "&Nonce=again", cipher));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(client, MessagePath, cipher));
        foreach (var offset in new[] { -15, 15 })
        {
            var timestamp = DateTimeOffset.UtcNow.AddMinutes(offset).ToUnixTimeSeconds().ToString();
            Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(client, Url(cipher, time: timestamp), cipher));
        }
        Assert.Equal(0, codec.Calls);
    }

    [Fact]
    public async Task Signed_post_with_custom_envelope_verifies_extracted_ciphertext_and_redacts_adapter_errors()
    {
        var codec = new TestCodec();
        var deliveries = 0;
        await using var app = Build();
        app.MapZStackQingTuiMessages(MessagePath, MessageOptions(codec), (_, _, _) =>
        {
            Interlocked.Increment(ref deliveries);
            return Task.CompletedTask;
        });
        using var client = await StartAsync(app);
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(client, Url("bad"), "envelope:bad"));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, Url("encoded"), "envelope:encoded"));
        Assert.Equal(2, codec.Calls);
        Assert.Equal(1, deliveries);
    }

    [Fact]
    public async Task Message_fields_and_enterprise_application_and_id_boundaries_are_checked_before_dispatch()
    {
        var delivered = new ConcurrentQueue<QingTuiUserMessage>();
        await using var app = Build(services => services.AddSingleton<IQingTuiCallbackInbox>(new QingTuiMemoryInbox()));
        Task Handle(QingTuiUserMessage message, IServiceProvider services, CancellationToken cancellation)
        {
            delivered.Enqueue(message);
            return Task.CompletedTask;
        }
        app.MapZStackQingTuiMessages(MessagePath, MessageOptions(), Handle);
        app.MapZStackQingTuiMessages("/other", MessageOptions(appId: "other", domain: null), Handle);
        using var client = await StartAsync(app);
        var other = Message.Replace("orders", "other");
        Assert.Equal(HttpStatusCode.Forbidden, await MessageAsync(client, other));
        Assert.Equal(HttpStatusCode.Forbidden, await MessageAsync(client, Message.Replace(Domain, "wrong")));
        Assert.Equal(HttpStatusCode.BadRequest, await MessageAsync(client, Message.Replace("\"id\":21", "\"id\":21,\"msg_id\":22")));
        Assert.Equal(HttpStatusCode.BadRequest, await MessageAsync(client, Message.Replace("\"id\"", "\"missing\"")));
        Assert.Equal(HttpStatusCode.BadRequest, await MessageAsync(client, Message.Replace("\"appid\"", "\"appid\":\"wrong\",\"appid\"")));
        Assert.Equal(HttpStatusCode.BadRequest, await MessageAsync(client, "[]"));
        Assert.Empty(delivered);
        Assert.Equal(HttpStatusCode.OK, await MessageAsync(client, Message));
        Assert.Equal(HttpStatusCode.OK, await MessageAsync(client, Message.Replace("\"id\":21", "\"msg_id\":\"21\"")));
        var message = Assert.Single(delivered);
        Assert.Equal("21", message.MessageId);
        Assert.Equal("orders", message.AppId);
        Assert.Equal("测试", message.Content);
        Assert.Equal(1760010000, message.Time);
        Assert.Equal("open", message.OpenId);
        Assert.Equal("text", message.Type);
        Assert.Equal(Domain, message.DomainId);
        Assert.Equal(HttpStatusCode.OK, await MessageAsync(client, other, path: "/other"));
        Assert.Equal(HttpStatusCode.OK, await MessageAsync(client, other.Replace(Domain, "extra"), path: "/other"));
        Assert.Equal(3, delivered.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rejects_oversized_buffers_with_or_without_known_length(bool chunked)
    {
        await using var app = Build();
        app.MapZStackQingTuiMessages(MessagePath, MessageOptions(max: 32), Done);
        using var client = await StartAsync(app);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await MessageAsync(client, Message, chunked));
    }

    [Fact]
    public async Task Invalid_configuration_is_rejected_before_startup()
    {
        await using var app = Build();
        foreach (var path in new[] { "", "/", "invalid", "//test", "/../test", "/{app}", "/a?b=c" })
        {
            Assert.Throws<ArgumentException>(() => app.MapZStackQingTuiMessages(path, MessageOptions(), Done));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => app.MapZStackQingTuiMessages(MessagePath, MessageOptions(max: 0), Done));
        Assert.Throws<ArgumentException>(() => app.MapZStackQingTuiMessages(MessagePath, MessageOptions(appId: ""), Done));
        Assert.Throws<ArgumentException>(() => app.MapZStackQingTuiMessages(MessagePath, MessageOptions(domain: " "), Done));
        Assert.Throws<ArgumentException>(() => new QingTuiAesCbcMessageCodec("YQ=="));
        Assert.Throws<ArgumentOutOfRangeException>(() => app.MapZStackQingTuiMessages(MessagePath, new()
        {
            AppId = "test",
            VerificationToken = Secret,
            Codec = new TestCodec(),
            ProcessingTimeout = TimeSpan.FromSeconds(5)
        }, Done));
    }

    private sealed class TestCodec : IQingTuiMessageCodec
    {
        public int Calls { get; private set; }
        public string ReadCiphertext(ReadOnlyMemory<byte> requestBody) =>
            Encoding.UTF8.GetString(requestBody.Span).Replace("envelope:", "");

        public string Decrypt(string ciphertext, bool isChallenge)
        {
            Calls++;
            return ciphertext == "encoded" ? Message : throw new InvalidOperationException(Secret);
        }
    }
}
