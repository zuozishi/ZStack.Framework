using EasyNetQ;
using EasyNetQ.AutoSubscribe;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ZStack.Messaging.EasyNetQ.Tests;

public sealed class RegistrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublisherOnlyIsLazyAndRepeatable()
    {
        var builder = BusFixture.Builder();
        builder.Services.AddZStackEasyNetQ(builder.Configuration.GetSection("EventBus"));
        Assert.Single(builder.Services, d => d.ServiceType == typeof(IBus));
        using var host = builder.Build();
        await host.StartAsync(Token);
        Assert.DoesNotContain(host.Services.GetServices<IHostedService>(), x => x is SubscriptionHost);
        var bus = host.Services.GetRequiredService<IBus>();
        Assert.Same(bus, host.Services.GetRequiredService<IBus>());
        var connection = host.Services.GetRequiredService<ConnectionConfiguration>();
        Assert.True(connection.MandatoryPublish && connection.PublisherConfirms && connection.PersistentMessages);
        Assert.Equal((ushort)1, connection.ConsumerDispatcherConcurrency);
        await host.StopAsync(Token);
    }

    [Theory]
    [InlineData("Hosts:0:Host", "")]
    [InlineData("Hosts:0:Port", "0")]
    [InlineData("Hosts:0:Port", "65536")]
    [InlineData("Hosts:0:Ssl:ServerName", "not a host")]
    [InlineData("Host", "localhost")]
    [InlineData("Port", "1234")]
    [InlineData("Prefix", " ")]
    [InlineData("Prefix", "amq.reserved")]
    [InlineData("ErrorQueueName", "")]
    [InlineData("UserName", "")]
    [InlineData("Password", "")]
    [InlineData("VirtualHost", " ")]
    [InlineData("Timeout", "00:00:00")]
    [InlineData("ConnectIntervalAttempt", "00:00:00")]
    [InlineData("RequestedHeartbeat", "00:00:00")]
    [InlineData("PrefetchCount", "0")]
    [InlineData("ConsumerDispatcherConcurrency", "0")]
    [InlineData("ConsumerDispatcherConcurrency", "51")]
    [InlineData("RetryDelay", "00:01:01")]
    [InlineData("MaxRetries", "11")]
    [InlineData("MaxRetries", "-1")]
    [InlineData("Timeout", "secret-invalid-time")]
    [InlineData("UnknownSetting", "secret-extra")]
    public async Task InvalidConfigurationFailsDuringStartupWithoutLeakingValues(string key, string value)
    {
        var builder = BusFixture.Builder();
        builder.Configuration[$"EventBus:{key}"] = value;
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(Token));
        Assert.Contains("EventBus", error.Message);
        Assert.DoesNotContain("secret", error.ToString());
    }

    [Fact]
    public async Task MissingHostsAndDuplicateEndpointsAreRejected()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration["test:Password"] = "not-for-logs";
        builder.Configuration["test:UserName"] = "fixture";
        builder.Services.AddZStackEasyNetQ(builder.Configuration.GetSection("test"));
        using var empty = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => empty.StartAsync(Token));
        Assert.Contains("test:Hosts", error.Message);

        var twice = BusFixture.Builder();
        twice.Configuration["EventBus:Hosts:1:Host"] = "127.0.0.1";
        twice.Configuration["EventBus:Hosts:1:Port"] = "1";
        using var duplicate = twice.Build();
        await Assert.ThrowsAsync<OptionsValidationException>(() => duplicate.StartAsync(Token));
    }

    [Fact]
    public async Task ConnectionSettingsAreFrozenAtStartupAndIsolatedPerHost()
    {
        var builder = BusFixture.Builder("one");
        builder.Configuration["EventBus:Hosts:0:Ssl:Enabled"] = "true";
        builder.Configuration["EventBus:Hosts:0:Ssl:ServerName"] = "rabbit.internal";
        builder.Configuration["EventBus:Hosts:1:Host"] = "other.internal";
        builder.Configuration["EventBus:Hosts:1:Port"] = "5671";
        builder.Configuration["EventBus:Hosts:1:Ssl:Enabled"] = "true";
        using var one = builder.Build();
        using var two = BusFixture.Builder("two").Build();
        await one.StartAsync(Token);
        await two.StartAsync(Token);
        builder.Configuration["EventBus:Prefix"] = "changed";
        var config = one.Services.GetRequiredService<ConnectionConfiguration>();
        Assert.Equal(2, config.Hosts.Count);
        Assert.True(config.Hosts[0].Ssl.Enabled && config.Hosts[0].Ssl.CheckCertificateRevocation);
        Assert.Equal("rabbit.internal", config.Hosts[0].Ssl.ServerName);
        Assert.Equal("other.internal", config.Hosts[1].Ssl.ServerName);
        Assert.Equal("one:Default_Error_Queue", one.Services.GetRequiredService<IConventions>().ErrorQueueNamingConvention(default));
        Assert.Equal("two:Default_Error_Queue", two.Services.GetRequiredService<IConventions>().ErrorQueueNamingConvention(default));
        Assert.NotSame(one.Services.GetRequiredService<IBus>(), two.Services.GetRequiredService<IBus>());
        await one.StopAsync(Token);
        await two.StopAsync(Token);
    }

    [Fact]
    public void ConventionsMatchBothLegacyQueueForms()
    {
        using var host = BusFixture.Builder().Build();
        var c = host.Services.GetRequiredService<IConventions>();
        var type = typeof(Payload);
        Assert.Equal($"default:{type.FullName}", c.ExchangeNamingConvention(type));
        Assert.Equal($"default:{type.FullName}:Handler", c.QueueNamingConvention(type, "Handler.Payload"));
        Assert.Equal("", c.TopicNamingConvention(type));
        Assert.Equal("ZStackTemplateEvents", c.ExchangeNamingConvention(typeof(LegacyEvent)));
        Assert.Equal("quorum", c.QueueTypeConvention(typeof(LegacyEvent)));
        Assert.Equal("ZStackTemplateEvents_Handler.Payload", c.QueueNamingConvention(typeof(LegacyEvent), "Handler.Payload"));
        Assert.Equal("default:Default_Error_Queue", c.ErrorQueueNamingConvention(default));
        Assert.Equal("default:ErrorExchange_demo", c.ErrorExchangeNamingConvention(new("", 1, false, "x", "demo", "q")));
    }

    [Fact]
    public void ConflictingRegistrationsFailEarly()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() => services.AddZStackConsumer<Payload, Handler>("handler"));
        services.AddEasyNetQ();
        var builder = BusFixture.Builder();
        var config = builder.Configuration.GetSection("EventBus");
        Assert.Throws<InvalidOperationException>(() => services.AddZStackEasyNetQ(config));
        Assert.Throws<InvalidOperationException>(() => builder.Services.AddZStackEasyNetQ(builder.Configuration.GetSection("different")));
        builder.Services.AddZStackConsumer<Payload, Handler>("one");
        Assert.Throws<InvalidOperationException>(() => builder.Services.AddZStackConsumer<Payload, Handler>("one"));
        Assert.Throws<ArgumentException>(() => builder.Services.AddZStackConsumer<Payload, Handler>("two", queueName: "amq.x"));
        Assert.Throws<ArgumentException>(() => builder.Services.AddZStackConsumer<Payload, Handler>("three", new string('汉', 86)));
        Assert.Throws<ArgumentException>(() => builder.Services.AddZStackConsumer<Payload, Handler>("four", queueName: "a\rb"));
    }

    [Fact]
    public async Task PhysicalQueueConflictsDetectedBeforeConnection()
    {
        var builder = BusFixture.Builder();
        builder.Services.AddZStackConsumer<Payload, Handler>("same.a")
            .AddZStackConsumer<Payload, Handler>("same.b");
        using var host = builder.Build();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Token));
        Assert.Contains("冲突", exception.Message);
    }

    [Fact]
    public async Task CustomErrorQueueIsReservedEvenWithoutAReader()
    {
        var builder = BusFixture.Builder();
        builder.Configuration["EventBus:ErrorQueueName"] = ":Default_Error_Queue";
        builder.Services.AddZStackConsumer<Payload, Handler>("main", queueName: ":Default_Error_Queue");
        using var host = builder.Build();
        var c = host.Services.GetRequiredService<IConventions>();
        Assert.Equal(":Default_Error_Queue", c.ErrorQueueNamingConvention(default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Token));
    }

    [Fact]
    public async Task MissingHandlerDependencyPreventsStartupBeforeOpeningTheConnection()
    {
        var builder = BusFixture.Builder();
        builder.Services.AddZStackConsumer<Payload, Incomplete>("missing");
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Token));
        Assert.Contains(nameof(IMissing), error.Message);
    }

    private interface IMissing;
    private sealed class Incomplete(IMissing dependency) : IConsumeAsync<Payload>
    {
        public Task ConsumeAsync(Payload message, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(dependency.ToString());
    }
}
