using EasyNetQ;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace ZStack.Messaging.EasyNetQ;

/// <summary>一个宿主对应一套 RabbitMQ 连接和命名规则。启动时读取配置快照。</summary>
public sealed class EventBusOptions
{
    /// <summary>缺省交换器、队列和错误队列的前缀。</summary>
    public string Prefix { get; set; } = "default";

    /// <summary>覆盖完整错误队列名。用于接管旧版已有队列。</summary>
    public string? ErrorQueueName { get; set; }

    /// <summary>至少提供一个 RabbitMQ 节点。</summary>
    public EventBusHost[] Hosts { get; set; } = [];

    /// <summary>虚拟主机。</summary>
    public string VirtualHost { get; set; } = "/";

    /// <summary>应用账号。</summary>
    public string UserName { get; set; } = "";

    /// <summary>从机密配置提供密码。</summary>
    public string Password { get; set; } = "";

    /// <summary>连接标识。</summary>
    public string? ClientName { get; set; }

    /// <summary>单个操作的超时。</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>连接重试间隔。</summary>
    public TimeSpan ConnectIntervalAttempt { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>心跳协商间隔。</summary>
    public TimeSpan RequestedHeartbeat { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>每个订阅允许的未确认消息数。</summary>
    public ushort PrefetchCount { get; set; } = 50;

    /// <summary>单个订阅的分派并发上限。</summary>
    public ushort ConsumerDispatcherConcurrency { get; set; } = 1;

    /// <summary>普通发布是否等待代理确认。错误转存始终要求确认。</summary>
    public bool PublisherConfirms { get; set; } = true;

    /// <summary>默认持久化普通消息。</summary>
    public bool PersistentMessages { get; set; } = true;

    /// <summary>普通发布默认要求可路由。错误转存始终要求可路由。</summary>
    public bool MandatoryPublish { get; set; } = true;

    /// <summary>一次投递首次失败后的重试次数，范围为 0 至 10。</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>本地重试间隔，期间保留原投递。</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    internal string Errors => ErrorQueueName ?? $"{Prefix}:Default_Error_Queue";
    internal string FailedErrors => Errors + ":Failed";

    internal ConnectionConfiguration Connection()
    {
        var connection = new ConnectionConfiguration
        {
            UserName = UserName,
            Password = Password,
            VirtualHost = VirtualHost,
            Timeout = Timeout,
            ConnectIntervalAttempt = ConnectIntervalAttempt,
            RequestedHeartbeat = RequestedHeartbeat,
            PrefetchCount = PrefetchCount,
            ConsumerDispatcherConcurrency = ConsumerDispatcherConcurrency,
            PublisherConfirms = PublisherConfirms,
            PersistentMessages = PersistentMessages,
            MandatoryPublish = MandatoryPublish
        };
        if (ClientName is not null)
        {
            connection.ClientName = ClientName;
        }
        foreach (var node in Hosts)
        {
            var host = new HostConfiguration(node.Host, node.Port);
            if (node.Ssl.Enabled)
            {
                host.Ssl.Enabled = true;
                host.Ssl.ServerName = node.Ssl.ServerName ?? node.Host;
                host.Ssl.CheckCertificateRevocation = node.Ssl.CheckCertificateRevocation;
            }
            connection.Hosts.Add(host);
        }
        return connection;
    }
}

/// <summary>单个 AMQP 节点。启用 TLS 时需配置对应端口。</summary>
public sealed class EventBusHost
{
    /// <summary>主机名或 IP 地址。</summary>
    public string Host { get; set; } = "";

    /// <summary>AMQP 端口。</summary>
    public ushort Port { get; set; } = 5672;

    /// <summary>当前节点的 TLS 设置。</summary>
    public EventBusSsl Ssl { get; set; } = new();
}

/// <summary>TLS 配置使用系统信任链和服务端名称校验。</summary>
public sealed class EventBusSsl
{
    /// <summary>启用 TLS。</summary>
    public bool Enabled { get; set; }

    /// <summary>证书中的服务端名称，默认使用 Host。</summary>
    public string? ServerName { get; set; }

    /// <summary>检查证书吊销状态。</summary>
    public bool CheckCertificateRevocation { get; set; } = true;
}

internal sealed class EventBusSetup(IConfigurationSection section) : IValidateOptions<EventBusOptions>
{
    internal IConfigurationSection Section { get; } = section;

    internal void Bind(EventBusOptions options)
    {
        try
        {
            Section.Bind(options, binder => binder.ErrorOnUnknownConfiguration = true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
        {
            // 绑定异常可能包含配置值。禁止把内部异常或原文带入启动日志。
            throw new OptionsValidationException(Options.DefaultName, typeof(EventBusOptions),
                [$"{Section.Path} 包含未知字段或无效值，请检查 Hosts、端口和时长等配置。"]);
        }
    }

    public ValidateOptionsResult Validate(string? name, EventBusOptions options)
    {
        var errors = new List<string>();
        void Check(bool valid, string key)
        {
            if (!valid)
            {
                errors.Add($"{Section.Path}:{key} 配置无效。");
            }
        }
        static bool Interval(TimeSpan value) => value >= TimeSpan.FromSeconds(1) && value <= TimeSpan.FromMinutes(10);
        Check(Names.Valid(options.Prefix), "Prefix");
        Check(Names.Valid(options.Errors) && Names.Valid(options.FailedErrors), "ErrorQueueName");
        Check(Names.Valid(options.VirtualHost, allowReserved: true), "VirtualHost");
        Check(!string.IsNullOrWhiteSpace(options.UserName), "UserName");
        Check(!string.IsNullOrEmpty(options.Password), "Password");
        Check(options.ClientName is null || Names.Valid(options.ClientName, allowReserved: true), "ClientName");
        Check(Interval(options.Timeout), "Timeout");
        Check(Interval(options.RequestedHeartbeat), "RequestedHeartbeat");
        Check(Interval(options.ConnectIntervalAttempt), "ConnectIntervalAttempt");
        Check(options.PrefetchCount > 0, "PrefetchCount");
        Check(options.ConsumerDispatcherConcurrency > 0 &&
              options.ConsumerDispatcherConcurrency <= options.PrefetchCount, "ConsumerDispatcherConcurrency");
        Check(options.MaxRetries is >= 0 and <= 10, "MaxRetries");
        Check(options.RetryDelay >= TimeSpan.Zero && options.RetryDelay <= TimeSpan.FromMinutes(1), "RetryDelay");
        Check(options.Hosts is { Length: > 0 }, "Hosts");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hosts = options.Hosts ?? [];
        for (var i = 0; i < hosts.Length; i++)
        {
            var node = hosts[i];
            if (node?.Ssl is null)
            {
                Check(false, $"Hosts:{i}");
                continue;
            }
            Check(Uri.CheckHostName(node.Host) != UriHostNameType.Unknown, $"Hosts:{i}:Host");
            Check(node.Port > 0, $"Hosts:{i}:Port");
            Check(seen.Add($"{node.Host}:{node.Port}"), $"Hosts:{i}");
            Check(node.Ssl.ServerName is null || Uri.CheckHostName(node.Ssl.ServerName) != UriHostNameType.Unknown,
                $"Hosts:{i}:Ssl:ServerName");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
