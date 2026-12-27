using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ZStack.Caching;

namespace ZStack.QingTui;

/// <summary>宿主内的轻推应用列表。</summary>
public sealed class QingTuiOptions
{
    internal const string DefaultHost = "https://open.qingtui.com";
    /// <summary>默认开放平台 HTTPS 地址，可由单个应用覆盖。</summary>
    public string Host { get; set; } = DefaultHost;
    /// <summary>每个应用必须有独立的 AppId。</summary>
    public List<QingTuiClientOptions> Clients { get; set; } = [];
}

/// <summary>单个应用的配置，只在创建客户端时读取。</summary>
public sealed class QingTuiClientOptions
{
    /// <summary>应用标识。</summary>
    public string AppId { get; set; } = "";
    /// <summary>应用密钥，由宿主从机密配置源提供。</summary>
    public string Secret { get; set; } = "";
    /// <summary>显示名称。</summary>
    public string DisplayName { get; set; } = "";
    /// <summary>单应用开放平台 HTTPS 地址。</summary>
    public string? Host { get; set; }
    /// <summary>Bearer 待办和流式文本使用的 HTTPS 地址。私有部署默认与 Host 一致。</summary>
    public string? AlternateHost { get; set; }
    /// <summary>允许签名及接收登录回调的 HTTPS 来源。未配置则禁用相关操作。</summary>
    public string[] TrustedWebOrigins { get; set; } = [];
}

/// <summary>按 AppId 显式选取客户端。</summary>
public interface IQingTuiClientService
{
    /// <summary>取得已注册应用。</summary>
    QingTuiClient Get(string appId);
    /// <summary>追加一个客户端。重复的 ID 会被拒绝。</summary>
    void Add(QingTuiClient client);
}

/// <summary>为每个宿主单独注册轻推服务。</summary>
public static class QingTuiServiceExtensions
{
    /// <summary>绑定 QingTuiClient 配置节。传入 HTTP 工厂时，由调用方拥有并管理客户端。</summary>
    public static IServiceCollection AddZStackQingTui(this IServiceCollection services, IConfigurationSection section,
        Func<IServiceProvider, HttpClient>? httpClientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(section);
        return services.AddZStackQingTui(options =>
        {
            try
            {
                section.Bind(options, b => b.ErrorOnUnknownConfiguration = true);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // 绑定器可能在异常链中包含配置原值或未知的键名。
                throw new InvalidOperationException("QingTuiClient 配置绑定失败，请检查 Clients 列表、字段名和类型。");
            }
        }, httpClientFactory);
    }

    /// <summary>显式注册应用。默认禁用重定向与 Cookie。注册和解析均不发网络请求。</summary>
    public static IServiceCollection AddZStackQingTui(this IServiceCollection services, Action<QingTuiOptions> configure,
        Func<IServiceProvider, HttpClient>? httpClientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        if (services.Any(x => x.ServiceType == typeof(IQingTuiClientService)))
            throw new InvalidOperationException("轻推服务已注册，请在同一列表配置多个应用。");
        var options = new QingTuiOptions();
        configure(options);
        if (options.Clients is not { Count: > 0 })
            throw new ArgumentException("请配置至少一个轻推应用。", nameof(configure));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var snapshots = new List<QingTuiClientOptions>();
        QingTuiClient.ValidateHost(options.Host);
        foreach (var client in options.Clients)
        {
            if (client is null || string.IsNullOrWhiteSpace(client.AppId) || string.IsNullOrWhiteSpace(client.Secret) ||
                !ids.Add(client.AppId) || client.TrustedWebOrigins is null)
                throw new ArgumentException("请检查 AppId 是否重复、密钥是否缺失和可信来源格式。", nameof(configure));
            QingTuiClient.ValidateHost(client.Host ?? options.Host);
            if (client.AlternateHost is not null)
                QingTuiClient.ValidateHost(client.AlternateHost);
            foreach (var origin in client.TrustedWebOrigins)
                QingTuiClient.ValidateOrigin(origin);
            snapshots.Add(new()
            {
                AppId = client.AppId,
                Secret = client.Secret,
                DisplayName = client.DisplayName,
                Host = client.Host ?? options.Host,
                AlternateHost = client.AlternateHost,
                TrustedWebOrigins = [.. client.TrustedWebOrigins]
            });
        }

        services.TryAddSingleton<IQingTuiCredentialStore>(provider =>
        {
            // 进程内互斥只适用于内存后端。Redis 必须显式提供共享密钥和跨实例协调。
            var cache = provider.GetService<IZStackCache>();
            return cache?.IsMemoryCache() == true
                ? new MemoryCredentialStore(cache, provider.GetService<TimeProvider>())
                : new MemoryCredentialStore();
        });
        if (httpClientFactory is null)
            services.AddSingleton<DefaultTransport>();
        services.AddSingleton<IQingTuiClientService>(provider =>
        {
            var http = httpClientFactory is null ? provider.GetRequiredService<DefaultTransport>().Http : httpClientFactory(provider);
            var store = provider.GetRequiredService<IQingTuiCredentialStore>();
            var clock = provider.GetService<TimeProvider>();
            var pool = new ClientPool();
            foreach (var app in snapshots)
                pool.Add(new QingTuiClient(app, http, store, clock));
            return pool;
        });
        return services;
    }

    private sealed class DefaultTransport : IDisposable
    {
        public HttpClient Http { get; } = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            Timeout = TimeSpan.FromMinutes(6)
        };

        public void Dispose() => Http.Dispose();
    }

    private sealed class ClientPool : IQingTuiClientService
    {
        private readonly ConcurrentDictionary<string, QingTuiClient> _clients = new(StringComparer.Ordinal);

        public QingTuiClient Get(string appId) => _clients.TryGetValue(appId, out var client)
            ? client : throw new KeyNotFoundException("未注册此轻推应用。");

        public void Add(QingTuiClient client)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (!_clients.TryAdd(client.AppId, client))
                throw new InvalidOperationException("不允许重复添加轻推应用。");
        }
    }
}
