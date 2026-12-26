using EasyNetQ;
using EasyNetQ.AutoSubscribe;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ZStack.Messaging.EasyNetQ;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    DisableDefaults = true,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
var bus = builder.Configuration.GetRequiredSection("EventBus");
if (Environment.GetEnvironmentVariable("ZSTACK_TEST_RABBITMQ_PORT") is { } port)
{
    bus["Hosts:0:Port"] = port;
}
bus["UserName"] = Environment.GetEnvironmentVariable("ZSTACK_TEST_RABBITMQ_USER");
bus["Password"] = Environment.GetEnvironmentVariable("ZSTACK_TEST_RABBITMQ_PASSWORD");

var receipt = new Receipt(Guid.NewGuid());
builder.Services.AddSingleton(receipt);
builder.Services.AddZStackEasyNetQ(bus)
    .AddZStackConsumer<GreetingEvent, GreetingHandler>("GreetingHandler.GreetingEvent");

using var host = builder.Build();
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
await host.StartAsync(timeout.Token);
try
{
    var publisher = host.Services.GetRequiredService<IBus>();
    await publisher.PubSub.PublishAsync(new GreetingEvent(receipt.Id), timeout.Token);
    await receipt.Received.Task.WaitAsync(timeout.Token);
    Console.WriteLine("EventBusDemo | published=1 received=1");
}
finally
{
    await host.StopAsync();
}

public sealed record GreetingEvent(Guid Id);

public sealed class Receipt(Guid id)
{
    public Guid Id { get; } = id;
    public TaskCompletionSource Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed class GreetingHandler(Receipt receipt) : IConsumeAsync<GreetingEvent>
{
    public Task ConsumeAsync(GreetingEvent message, CancellationToken cancellationToken)
    {
        if (message.Id == receipt.Id)
        {
            receipt.Received.TrySetResult();
        }
        return Task.CompletedTask;
    }
}
