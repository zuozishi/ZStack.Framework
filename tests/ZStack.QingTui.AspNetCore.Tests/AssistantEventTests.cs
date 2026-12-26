using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using static ZStack.QingTui.AspNetCore.Tests.WebhookFixture;

namespace ZStack.QingTui.AspNetCore.Tests;

public sealed class AssistantEventTests
{
    [Fact]
    public async Task Only_trusted_callers_can_echo_exact_challenge_bytes_or_deliver_notifications()
    {
        var calls = 0;
        await using var app = Build();
        app.MapZStackQingTuiEvents(EventPath, EventOptions(), (_, _, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        });
        using var client = await StartAsync(app);
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(client, EventPath, Challenge));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(client, EventPath, Event));
        client.DefaultRequestHeaders.Add("Test-Access", "wrong");
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(client, EventPath, Event));
        client.DefaultRequestHeaders.Remove("Test-Access");
        client.DefaultRequestHeaders.Add("Test-Access", "grant");
        using var body = new StringContent(Challenge, Encoding.UTF8, "application/json");
        using var result = await client.PostAsync(EventPath, body, Token);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal("application/json", result.Content.Headers.ContentType?.MediaType);
        Assert.True(result.Headers.CacheControl?.NoStore);
        Assert.Equal(Encoding.UTF8.GetBytes(Challenge), await result.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(client, EventPath, """{"CHALLENGE":"ok","type":"event_callback"}"""));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(client, EventPath, """{"CHALLENGE":"a","CHALLENGE":"b"}"""));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(client, EventPath, """{"CHALLENGE":""}"""));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(client, EventPath, Event.Replace(AppId, "other")));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(client, EventPath, Event.Replace(Domain, "other")));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(client, EventPath, Event.Replace("event_callback", "other")));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(client, EventPath, Event.Replace("event_id", "id")));
        Assert.Equal(0, calls);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, EventPath, Event));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Anonymous_metadata_cannot_disable_inbound_authentication()
    {
        await using var app = Build();
        app.MapZStackQingTuiEvents(EventPath, EventOptions(), Done).AllowAnonymous();
        using var client = await StartAsync(app);
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(client, EventPath, Challenge));
        client.DefaultRequestHeaders.Add("Test-Access", "wrong");
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(client, EventPath, Event));
    }

    [Fact]
    public async Task Event_authorization_and_configuration_are_required()
    {
        await using var app = Build();
        Assert.Throws<ArgumentException>(() => app.MapZStackQingTuiEvents(EventPath,
            new() { AppId = "test", AuthorizationPolicy = " " }, Done));
        Assert.Throws<ArgumentOutOfRangeException>(() => app.MapZStackQingTuiEvents(EventPath, EventOptions(0), Done));
    }

    [Fact]
    public async Task Event_and_message_with_identical_ids_have_separate_receipts_and_fresh_scopes()
    {
        var scopes = new ConcurrentQueue<Receiver>();
        var events = new ConcurrentQueue<QingTuiAssistantEvent>();
        await using var app = Build(services =>
        {
            services.AddSingleton<IQingTuiCallbackInbox>(new QingTuiMemoryInbox());
            services.AddScoped<Receiver>();
        });
        app.MapZStackQingTuiEvents(EventPath, EventOptions(), (e, services, _) =>
        {
            scopes.Enqueue(services.GetRequiredService<Receiver>());
            events.Enqueue(e);
            return Task.CompletedTask;
        });
        app.MapZStackQingTuiMessages(MessagePath, MessageOptions(), (_, services, _) =>
        {
            scopes.Enqueue(services.GetRequiredService<Receiver>());
            return Task.CompletedTask;
        });
        using var client = await StartAsync(app);
        client.DefaultRequestHeaders.Add("Test-Access", "grant");
        Assert.Equal(HttpStatusCode.OK, await MessageAsync(client, Message));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, EventPath, Event, chunked: true));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, EventPath, Event));

        var mention = Assert.Single(events);
        Assert.Equal("21", mention.EventId);
        Assert.Equal("orders", mention.AppId);
        Assert.Equal(Domain, mention.DomainId);
        Assert.Equal(1760010000, mention.EventTime);
        Assert.Equal("app_mention", mention.Type);
        Assert.Equal("open", mention.OpenId);
        Assert.Equal("45", mention.AccountId);
        Assert.Equal("qa", mention.ChannelId);
        Assert.Equal("group", mention.ChatType);
        Assert.Equal("测试", mention.Text);

        var reply = Event.Replace("app_mention", "message").Replace("\"21\"", "\"22\"");
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, EventPath, reply));
        Assert.Equal("message", events.Last().Type);
        Assert.Equal(3, scopes.Distinct().Count());
        Assert.All(scopes, scope => Assert.True(scope.Disposed));
    }

    [Theory]
    [InlineData("member_joined_channel")]
    [InlineData("member_left_channel")]
    public async Task Member_events_preserve_group_identity_and_accounts(string type)
    {
        var body = $$$"""
            {"domain_id":"test-domain","app_id":"orders","type":"event_callback","event_id":"21","event_time":1760010000,
             "event":{"type":"{{{type}}}","accounts":["alice","bob"],"channel_id":"qa","channel_type":"group","operator":""}}
            """;
        QingTuiAssistantEvent? delivery = null;
        await using var app = Build();
        app.MapZStackQingTuiEvents(EventPath, EventOptions(), (e, _, _) =>
        {
            delivery = e;
            return Task.CompletedTask;
        });
        using var client = await StartAsync(app);
        client.DefaultRequestHeaders.Add("Test-Access", "grant");
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, EventPath, body));
        Assert.NotNull(delivery);
        Assert.Equal(type, delivery.Type);
        Assert.Equal(["alice", "bob"], delivery.Accounts);
        Assert.Equal("qa", delivery.ChannelId);
        Assert.Equal("group", delivery.ChannelType);
        Assert.Equal("", delivery.Operator);
    }

    [Fact]
    public async Task Failed_delivery_is_retryable_and_handler_details_are_never_returned()
    {
        var attempts = 0;
        await using var app = Build();
        app.MapZStackQingTuiEvents(EventPath, EventOptions(), (_, _, _) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                throw new InvalidOperationException("private: " + Secret);
            }
            return Task.CompletedTask;
        });
        using var client = await StartAsync(app);
        client.DefaultRequestHeaders.Add("Test-Access", "grant");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await PostAsync(client, EventPath, Event));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, EventPath, Event));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, EventPath, Event));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task Non_cooperative_handler_keeps_scope_and_claim_after_http_deadline()
    {
        var ready = new TaskCompletionSource<Receiver>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        await using var app = Build(services => services.AddScoped<Receiver>());
        app.MapZStackQingTuiEvents(EventPath, EventOptions(350), async (_, services, _) =>
        {
            Interlocked.Increment(ref attempts);
            ready.TrySetResult(services.GetRequiredService<Receiver>());
            await release.Task;
        });
        using var client = await StartAsync(app);
        client.DefaultRequestHeaders.Add("Test-Access", "grant");
        var slow = PostAsync(client, EventPath, Event);
        try
        {
            var scope = await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await slow.WaitAsync(TimeSpan.FromSeconds(5), Token));
            Assert.False(scope.Disposed);
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.Equal(HttpStatusCode.OK, await PostAsync(client, EventPath, Event));
        Assert.True((await ready.Task).Disposed);
        Assert.Equal(1, attempts);
    }

    private sealed class Receiver : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
