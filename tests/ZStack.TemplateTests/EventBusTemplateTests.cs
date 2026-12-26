using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ZStack.TemplateTests;

public sealed partial class TemplateTests
{
    private const string RabbitMqPort = "ZSTACK_TEST_RABBITMQ_PORT";
    private const string RabbitMqLive = "RabbitMqLive";
    private const string ConsumerLogging = "--Logging:LogLevel:OrderSubmittedConsumer=Information";
    private const string SimpleConsole = "--Logging:Console:FormatterName=simple";
    private const string Receipt = "OrderSubmitted | received=";

    public static TheoryData<string> EventBusModes()
    {
        var modes = new TheoryData<string> { "Offline" };
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RabbitMqPort)))
        {
            modes.Add(RabbitMqLive);
        }
        return modes;
    }

    [Theory]
    [MemberData(nameof(EventBusModes))]
    public async Task EventBusConsole(string mode)
    {
        const string demo = "--EventBusDemo:Publish=true";
        const string success = "EventBusDemo | published=1 received=1";
        var app = await PublishEventBusAsync(false, mode);
        var directory = Path.GetDirectoryName(app)!;
        var runtime = await File.ReadAllTextAsync(Path.ChangeExtension(app, ".runtimeconfig.json"), Token);
        Assert.DoesNotContain("Microsoft.AspNetCore.App", runtime);
        if (mode == RabbitMqLive)
        {
            var environment = RabbitMqEnvironment();
            var normal = await packages.Dotnet.RunWithEnvironmentAsync(directory, environment,
                app, ConsumerLogging, SimpleConsole);
            Assert.DoesNotContain(Receipt, normal);
            Assert.DoesNotContain(success, normal);
            var log = await packages.Dotnet.RunWithEnvironmentAsync(directory, environment,
                app, demo, ConsumerLogging, SimpleConsole);
            Assert.Contains(success, log);
            var line = Assert.Single(log.Split('\n'), line => line.Contains(Receipt, StringComparison.Ordinal));
            Assert.True(Guid.TryParse(line.Split(Receipt)[1].Trim(), out var id) && id != Guid.Empty);
            return;
        }

        var offline = await packages.Dotnet.RunAsync(directory, app, "--Logging:Console:FormatterName=json");
        Assert.Equal(100, ReadBatchSize(offline));
        Assert.DoesNotContain(success, offline);
        foreach (var option in new[] { demo, "--EventBusDemo:Listen=true" })
        {
            var log = await packages.Dotnet.RunAsync(directory, 1, app, option);
            Assert.DoesNotContain(success, log);
        }
        var missing = await packages.Dotnet.RunAsync(directory, 1, app, "--EventBus:Hosts:0:Host=127.0.0.1");
        Assert.Contains("EventBus:Password", missing);
        var malformed = await packages.Dotnet.RunAsync(directory, 1, app, "--EventBus:Timeout=invalid-private-value");
        Assert.Contains("EventBus", malformed);
        Assert.DoesNotContain("invalid-private-value", malformed);

        await File.WriteAllTextAsync(Path.Combine(directory, "appsettings.json"), """{"EventBus": {}}""", Token);
        var empty = await packages.Dotnet.RunAsync(directory, 1, app);
        Assert.Contains("EventBus:Hosts", empty);
    }

    [Theory]
    [MemberData(nameof(EventBusModes))]
    public async Task EventBusWebApi(string mode)
    {
        const string path = "/api/examples/eventbus";
        const string development = "--environment=Development";
        var app = await PublishEventBusAsync(true, mode);
        if (mode == RabbitMqLive)
        {
            await packages.Dotnet.WithServerEnvironmentAsync(app, RabbitMqEnvironment(), async (client, output) =>
            {
                using var response = await client.PostAsync(path, null, Token);
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                var result = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
                var orderId = result.GetProperty("orderId").GetGuid();
                Assert.NotEqual(Guid.Empty, orderId);
                Assert.False(result.TryGetProperty("received", out _));

                // 202 只说明发布调用成功。独立等待消费者记录相同的订单号。
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var expected = Receipt + orderId;
                while (await output.ReadLineAsync(timeout.Token) is { } line)
                {
                    if (line.TrimEnd().EndsWith(expected, StringComparison.Ordinal))
                    {
                        return;
                    }
                }
                Assert.Fail($"Web API 退出前未观察到订单 {orderId} 的消费记录。");
            }, development, ConsumerLogging, SimpleConsole);
            return;
        }

        await packages.Dotnet.WithServerAsync(app, async client =>
        {
            using var response = await client.PostAsync(path, null, Token);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        });
        await packages.Dotnet.WithServerAsync(app, async client =>
        {
            using var response = await client.PostAsync(path, null, Token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var health = await client.GetFromJsonAsync<JsonElement>("/api/health", Token);
            Assert.Equal("ok", health.GetProperty("status").GetString());
        }, development);
    }

    private async Task<string> PublishEventBusAsync(bool web, string mode)
    {
        var name = (web ? "Events.Api." : "Events.Worker.") + mode;
        var directory = await packages.GenerateAsync(web ? "zstack-webapi" : "zstack-console",
            name, false, "--eventbus");
        packages.CheckReferences(web ? Path.Combine(directory, "src") : directory,
            web ? "ZStack.AspNetCore" : "ZStack.Configuration", "ZStack.Messaging.EasyNetQ");
        if (web && mode != RabbitMqLive)
        {
            await RunGeneratedTestsAsync(directory, name, "EventBusRequiresConfiguration");
        }

        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", web ? "src" : ".",
            "-c", "Release", "--no-restore", "-o", output);
        Assert.True(File.Exists(Path.Combine(output, "EasyNetQ.dll")));
        Assert.True(File.Exists(Path.Combine(output, "RabbitMQ.Client.dll")));
        return Path.Combine(output, name + ".dll");
    }

    private static Dictionary<string, string> RabbitMqEnvironment()
    {
        static string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"缺少 RabbitMQ 测试环境变量 {key}。");

        if (!ushort.TryParse(Required(RabbitMqPort), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port == 0)
        {
            throw new InvalidOperationException("RabbitMQ 测试只允许专用回环端口。");
        }
        return new()
        {
            ["EventBus__Hosts__0__Host"] = "127.0.0.1",
            ["EventBus__Hosts__0__Port"] = port.ToString(CultureInfo.InvariantCulture),
            ["EventBus__VirtualHost"] = "zstack_test_bus",
            ["EventBus__Prefix"] = $"zstack_test_templates_{Guid.NewGuid():N}",
            ["EventBus__UserName"] = Required("ZSTACK_TEST_RABBITMQ_USER"),
            ["EventBus__Password"] = Required("ZSTACK_TEST_RABBITMQ_PASSWORD")
        };
    }
}
