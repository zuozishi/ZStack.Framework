using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;

namespace ZStack.QingTui.Redis;

/// <summary>通过 Redis 共享加密的轻推凭据。连接由宿主持有，单次刷新最多 45 秒。</summary>
public sealed class RedisQingTuiCredentialStore : IQingTuiCredentialStore
{
    private static readonly ActivitySource Source = new("ZStack.QingTui.Redis");

    private const string Publish = """
        if redis.call('GET', KEYS[1]) ~= ARGV[1] then return 0 end
        redis.call('SET', KEYS[2], ARGV[2], 'PX', ARGV[3])
        redis.call('DEL', KEYS[1])
        return 1
        """;

    private readonly IDatabase _database;
    private readonly byte[] _encryptionKey;
    private readonly string _prefix;

    /// <summary>同一部署的所有应用实例使用相同的前缀和 32 字节独立密钥。</summary>
    public RedisQingTuiCredentialStore(IConnectionMultiplexer connection, string keyPrefix, byte[] encryptionKey,
        int database = -1)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Validate(keyPrefix, encryptionKey, database);
        _database = connection.GetDatabase(database);
        _encryptionKey = encryptionKey.ToArray();
        _prefix = keyPrefix;
    }

    internal static void Validate(string prefix, byte[] encryptionKey, int database)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        if (prefix.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '{' or '}'))
            throw new ArgumentException("Redis 前缀不能包含空白、控制字符或大括号。", nameof(prefix));
        if (encryptionKey is not { Length: 32 })
            throw new ArgumentException("凭据加密密钥须为 32 字节。", nameof(encryptionKey));
        ArgumentOutOfRangeException.ThrowIfLessThan(database, -1);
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
        var name = $"{_prefix}:qt:{{{key}}}";
        RedisKey lease = name + ":lock";
        var owner = Guid.NewGuid().ToString("N");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var waited = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var current = await ReadAsync(name, ct);
            if (current is not null && reusable(current))
            {
                activity?.SetTag("zstack.qingtui.redis.result", "hit");
                return current;
            }
            if (await _database.LockTakeAsync(lease, owner, TimeSpan.FromMinutes(1)).WaitAsync(ct))
                break;
            if (!waited)
            {
                activity?.SetTag("zstack.qingtui.redis.waited", true);
                waited = true;
            }
            await Task.Delay(Random.Shared.Next(50, 151), ct);
        }

        var published = false;
        try
        {
            // 获取锁前，另一个实例可能已经完成签发。
            var latest = await ReadAsync(name, ct);
            if (latest is not null && reusable(latest))
            {
                activity?.SetTag("zstack.qingtui.redis.result", "hit");
                return latest;
            }
            var updated = await renew(latest, ct);
            ct.ThrowIfCancellationRequested();
            var keepUntil = updated.RefreshTokenExpiresAt > updated.ExpiresAt
                ? updated.RefreshTokenExpiresAt.Value : updated.ExpiresAt;
            var ttl = (long)(keepUntil - DateTimeOffset.UtcNow).TotalMilliseconds;
            if (ttl <= 0 || !reusable(updated))
                throw new InvalidOperationException("拒绝发布过期的轻推凭据。");
            var result = await _database.ScriptEvaluateAsync(Publish, [lease, name],
                [owner, Protect(updated, name), ttl]).WaitAsync(ct);
            published = (long)result == 1;
            activity?.SetTag("zstack.qingtui.redis.result", published ? "stored" : "lock_lost");
            if (!published)
                throw new InvalidOperationException("轻推凭据刷新期间失去 Redis 锁。");
            return updated;
        }
        finally
        {
            if (!published)
                await _database.LockReleaseAsync(lease, owner);
        }
    }

    private async Task<QingTuiCredential?> ReadAsync(string name, CancellationToken cancellationToken)
    {
        var data = (byte[]?)await _database.StringGetAsync(name).WaitAsync(cancellationToken);
        if (data is null)
            return null;
        if (data.Length < 28)
            throw new InvalidOperationException("轻推凭据记录损坏。");
        byte[] plain = new byte[data.Length - 28];
        try
        {
            using var cipher = new AesGcm(_encryptionKey, 16);
            cipher.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(name));
            return JsonSerializer.Deserialize<QingTuiCredential>(plain)
                ?? throw new InvalidOperationException("轻推凭据记录为空。");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private byte[] Protect(QingTuiCredential record, string name)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(record);
        try
        {
            byte[] data = new byte[28 + plain.Length];
            var nonce = data.AsSpan(0, 12);
            RandomNumberGenerator.Fill(nonce);
            using var cipher = new AesGcm(_encryptionKey, 16);
            cipher.Encrypt(nonce, plain, data.AsSpan(28), data.AsSpan(12, 16), Encoding.UTF8.GetBytes(name));
            return data;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}

/// <summary>注册共享的应用令牌和 JS 票据存储。</summary>
public static class RedisQingTuiExtensions
{
    /// <summary>从宿主解析 IConnectionMultiplexer。密钥应来自机密配置，不要复用 AppSecret。</summary>
    public static IServiceCollection AddZStackQingTuiRedis(this IServiceCollection services, string keyPrefix,
        byte[] encryptionKey, int database = -1)
    {
        ArgumentNullException.ThrowIfNull(services);
        RedisQingTuiCredentialStore.Validate(keyPrefix, encryptionKey, database);
        var key = encryptionKey.ToArray();
        services.Replace(ServiceDescriptor.Singleton<IQingTuiCredentialStore>(provider =>
            new RedisQingTuiCredentialStore(provider.GetRequiredService<IConnectionMultiplexer>(), keyPrefix, key, database)));
        return services;
    }
}
