using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;
using ZStack.Caching.Redis;

namespace ZStack.QingTui.Redis;

/// <summary>通过 Redis 共享加密的轻推凭据。连接由宿主持有，单次刷新最多 45 秒。</summary>
public sealed class RedisQingTuiCredentialStore : IQingTuiCredentialStore
{
    private static readonly ActivitySource Source = new("ZStack.QingTui.Redis");

    private readonly RedisLeaseCache _cache;
    private readonly CredentialProtector _protector;
    private readonly TimeProvider _clock;

    /// <summary>使用宿主连接和原有的轻推专用前缀。</summary>
    public RedisQingTuiCredentialStore(IConnectionMultiplexer connection, string keyPrefix, byte[] encryptionKey,
        int database = -1)
        : this(new RedisLeaseCache(connection, keyPrefix, database), encryptionKey) { }

    /// <summary>复用 AddZStackRedisCache 注册的连接、数据库及隔离的租约缓存。</summary>
    public RedisQingTuiCredentialStore(RedisLeaseCache cache, byte[] encryptionKey, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ValidateKey(encryptionKey);
        _cache = cache;
        _protector = new CredentialProtector(encryptionKey.ToArray());
        _clock = timeProvider ?? TimeProvider.System;
    }

    internal static void ValidateKey(byte[] encryptionKey)
    {
        if (encryptionKey is not { Length: 32 })
            throw new ArgumentException("凭据加密密钥须为 32 字节。", nameof(encryptionKey));
    }

    /// <inheritdoc/>
    public async Task<QingTuiCredential> GetOrUpdateAsync(string key, Func<QingTuiCredential, bool> reusable,
        Func<QingTuiCredential?, CancellationToken, Task<QingTuiCredential>> renew, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(reusable);
        ArgumentNullException.ThrowIfNull(renew);
        using var activity = Source.StartActivity("QingTui.Redis.GetOrUpdate");
        try
        {
            var result = await GetOrUpdateCoreAsync(key, reusable, renew, cancellationToken, activity);
            activity?.SetStatus(ActivityStatusCode.Ok);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            activity?.SetTag("zstack.qingtui.canceled", true);
            throw;
        }
        catch (Exception error)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("error.type", error switch
            {
                OperationCanceledException or TimeoutException => "Timeout",
                CryptographicException => "Encryption",
                QingTuiException => "Renewal",
                _ => "Credentials"
            });
            throw;
        }
    }

    private async Task<QingTuiCredential> GetOrUpdateCoreAsync(string key, Func<QingTuiCredential, bool> reusable,
        Func<QingTuiCredential?, CancellationToken, Task<QingTuiCredential>> renew, CancellationToken cancellationToken,
        Activity? activity)
    {
        var record = $"qt:{{{key}}}";
        var name = _cache.GetStorageKey(record);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        while (true)
        {
            var current = await ReadAsync();
            if (current is not null && reusable(current))
            {
                activity?.SetTag("zstack.qingtui.redis.result", "hit");
                return current;
            }

            await using var lease = await _cache.TryAcquireAsync(record, TimeSpan.FromMinutes(1), ct);
            if (lease is null)
            {
                activity?.SetTag("zstack.qingtui.redis.waited", true);
                await Task.Delay(Random.Shared.Next(50, 151), ct);
                continue;
            }

            // 获取锁前，另一个实例可能已经完成签发。
            var latest = await ReadAsync();
            if (latest is not null && reusable(latest))
            {
                activity?.SetTag("zstack.qingtui.redis.result", "hit");
                return latest;
            }
            var updated = await renew(latest, ct);
            ct.ThrowIfCancellationRequested();
            if (!reusable(updated))
                throw new InvalidOperationException("拒绝发布过期的轻推凭据。");
            var ttl = updated.Retention(_clock.GetUtcNow());
            var published = await lease.TryPublishAsync(_protector.Protect(updated, name), ttl, ct);
            activity?.SetTag("zstack.qingtui.redis.result", published ? "stored" : "lock_lost");
            if (!published)
                throw new InvalidOperationException("轻推凭据刷新期间失去 Redis 锁。");
            return updated;
        }

        async Task<QingTuiCredential?> ReadAsync()
        {
            var data = await _cache.GetAsync(record, ct);
            return data is null ? null : _protector.Unprotect(data, name);
        }
    }
}

/// <summary>注册共享的应用令牌和 JS 票据存储。</summary>
public static class RedisQingTuiExtensions
{
    /// <summary>复用 AddZStackRedisCache 配置。首次访问时才连接 Redis，缺少后端时解析失败。</summary>
    public static IServiceCollection AddZStackQingTuiRedis(this IServiceCollection services, byte[] encryptionKey)
    {
        ArgumentNullException.ThrowIfNull(services);
        RedisQingTuiCredentialStore.ValidateKey(encryptionKey);
        var key = encryptionKey.ToArray();
        services.Replace(ServiceDescriptor.Singleton<IQingTuiCredentialStore>(provider =>
            new RedisQingTuiCredentialStore(provider.GetRequiredService<RedisLeaseCache>(), key, provider.GetService<TimeProvider>())));
        return services;
    }

    /// <summary>从宿主解析 IConnectionMultiplexer。密钥应来自机密配置，不要复用 AppSecret。</summary>
    public static IServiceCollection AddZStackQingTuiRedis(this IServiceCollection services, string keyPrefix,
        byte[] encryptionKey, int database = -1)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyPrefix);
        if (keyPrefix.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '{' or '}'))
            throw new ArgumentException("Redis 前缀不能包含空白、控制字符或大括号。", nameof(keyPrefix));
        ArgumentOutOfRangeException.ThrowIfLessThan(database, -1);
        RedisQingTuiCredentialStore.ValidateKey(encryptionKey);
        var key = encryptionKey.ToArray();
        services.Replace(ServiceDescriptor.Singleton<IQingTuiCredentialStore>(provider =>
            new RedisQingTuiCredentialStore(
                new RedisLeaseCache(provider.GetRequiredService<IConnectionMultiplexer>(), keyPrefix, database),
                key, provider.GetService<TimeProvider>())));
        return services;
    }
}
