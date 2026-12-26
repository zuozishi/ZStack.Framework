using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using ZStack.Caching;

namespace ZStack.QingTui;

/// <summary>仅供受信任的凭据存储使用，禁止将内容写入日志或返回给浏览器。</summary>
public sealed class QingTuiCredential
{
    /// <summary>本次签发的唯一版本，用于并发失效通知。</summary>
    public required string Version { get; init; }
    /// <summary>访问令牌或 JS 票据。</summary>
    public required string Value { get; init; }
    /// <summary>提前刷新时间。</summary>
    public required DateTimeOffset RefreshAfter { get; init; }
    /// <summary>最迟可使用时间。</summary>
    public required DateTimeOffset ExpiresAt { get; init; }
    /// <summary>可选刷新令牌。</summary>
    public string? RefreshToken { get; init; }
    /// <summary>刷新令牌自身的到期时间，不随普通续期延长。</summary>
    public DateTimeOffset? RefreshTokenExpiresAt { get; init; }

    // 访问令牌过期后，仍需保留尚可用于续期的刷新令牌。存储期限不参与可用性判断。
    internal TimeSpan Retention(DateTimeOffset now)
    {
        var end = RefreshTokenExpiresAt > ExpiresAt ? RefreshTokenExpiresAt.Value : ExpiresAt;
        var milliseconds = (end - now).Ticks / TimeSpan.TicksPerMillisecond;
        if (milliseconds <= 0)
            throw new InvalidOperationException("拒绝保存过期的轻推凭据。");
        var ttl = TimeSpan.FromMilliseconds(milliseconds);
        var maximum = TimeSpan.FromDays(365);
        return ttl < maximum ? ttl : maximum;
    }
}

/// <summary>一个宿主内的应用凭据存储。多实例时由存储实现跨进程协调。</summary>
public interface IQingTuiCredentialStore
{
    /// <summary>读取凭据。若不可复用，须在互斥区内重新读取、再次判断并且仅在刷新成功后保存。</summary>
    Task<QingTuiCredential> GetOrUpdateAsync(string key, Func<QingTuiCredential, bool> reusable,
        Func<QingTuiCredential?, CancellationToken, Task<QingTuiCredential>> renew, CancellationToken cancellationToken);
}

internal sealed class MemoryCredentialStore(IZStackCache? cache = null, TimeProvider? clock = null) : IQingTuiCredentialStore
{
    // 通用内存缓存可被其他业务读取和搜索，只交给它按宿主独立加密后的快照。
    private readonly CredentialProtector? _protector = cache is null ? null : new(RandomNumberGenerator.GetBytes(32));

    private sealed class Entry
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public QingTuiCredential? Current;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    public async Task<QingTuiCredential> GetOrUpdateAsync(string key, Func<QingTuiCredential, bool> reusable,
        Func<QingTuiCredential?, CancellationToken, Task<QingTuiCredential>> renew, CancellationToken cancellationToken)
    {
        var name = cache is null ? key : "qt:" + key;
        var entry = _entries.GetOrAdd(name, static _ => new());
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            var current = entry.Current;
            if (cache is not null)
            {
                var snapshot = await cache.GetAsync<byte[]>(name, cancellationToken);
                current = snapshot.Found ? _protector!.Unprotect(snapshot.Value, name) : null;
            }
            if (current is not null && reusable(current))
                return current;
            var updated = await renew(current, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (cache is null)
                return entry.Current = updated;
            if (!reusable(updated))
                throw new InvalidOperationException("拒绝保存不可用的轻推凭据。");
            var ttl = updated.Retention((clock ?? TimeProvider.System).GetUtcNow());
            await cache.SetAsync(name, _protector!.Protect(updated, name), new CacheExpiration(ttl), cancellationToken);
            return updated;
        }
        finally
        {
            entry.Gate.Release();
        }
    }
}

// 按应用和凭据类型合并并发请求。等待者取消不会中断其他请求共用的刷新。
internal sealed class CredentialSlot(string scope, string kind, IQingTuiCredentialStore store, TimeProvider clock,
    Func<QingTuiCredential?, CancellationToken, Task<QingTuiCredential>> renew)
{
    private readonly string _key = scope + ":" + kind;
    private readonly Lock _gate = new();
    private Task<QingTuiCredential>? _pending;
    private string? _observed;
    private volatile string? _rejected;

    public static string MakeScope(string host, string appId, string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { host, appId, secret })));

    public void Reject(QingTuiCredential credential)
    {
        lock (_gate)
        {
            // 旧请求的失效响应可能在下一版也被拒绝后才到达。
            if (credential.Version == _observed)
                _rejected = credential.Version;
        }
    }

    public Task<QingTuiCredential> GetAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_pending is not { IsCompleted: false })
                _pending = LoadAsync();
            return _pending.WaitAsync(cancellationToken);
        }
    }

    private bool Reusable(QingTuiCredential value)
    {
        var now = clock.GetUtcNow();
        return !string.IsNullOrWhiteSpace(value.Value) && !string.IsNullOrWhiteSpace(value.Version)
            && value.Version != _rejected && value.RefreshAfter > now && value.ExpiresAt > now;
    }

    private async Task<QingTuiCredential> LoadAsync()
    {
        // 多个等待者共用一次装载。仅实际装载者创建跨度，取消等待不会结束这个跨度。
        using var activity = QingTuiTracing.Source.StartActivity("QingTui.Credential");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            var load = activity?.IsAllDataRequested == true ? TraceRenewal(activity) : renew;
            var result = await store.GetOrUpdateAsync(_key, Reusable, load, timeout.Token);
            lock (_gate)
            {
                if (!Reusable(result))
                    throw new QingTuiException(QingTuiFailure.Credentials);
                _observed = result.Version;
            }
            if (activity?.IsAllDataRequested == true && activity.GetTagItem("zstack.qingtui.cache") is null)
                activity.SetTag("zstack.qingtui.cache", "hit");
            activity?.SetStatus(ActivityStatusCode.Ok);
            return result;
        }
        catch (QingTuiException error)
        {
            QingTuiTracing.Fail(activity, error);
            throw;
        }
        catch (Exception)
        {
            var error = new QingTuiException(QingTuiFailure.Credentials);
            QingTuiTracing.Fail(activity, error);
            throw error;
        }
    }

    private Func<QingTuiCredential?, CancellationToken, Task<QingTuiCredential>> TraceRenewal(Activity activity)
    {
        activity.SetTag("zstack.qingtui.credential", kind);
        return (previous, token) =>
        {
            activity.SetTag("zstack.qingtui.cache", previous is null ? "miss" : "refresh");
            return renew(previous, token);
        };
    }
}

public sealed partial class QingTuiClient
{
    private long? _lastIssue;

    /// <summary>获取当前有效的应用访问令牌。只用于可信服务端。</summary>
    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        (await _access.GetAsync(cancellationToken)).Value;

    /// <summary>获取 JS 签名票据。不要把票据发给网页。</summary>
    public async Task<string> GetJsApiTicketAsync(CancellationToken cancellationToken = default) =>
        (await _ticket.GetAsync(cancellationToken)).Value;

    /// <summary>当外部调用发现令牌已过期时，按被拒绝的旧值刷新，避免覆盖其他实例已取得的新令牌。</summary>
    public async Task<string> RefreshTokenAsync(string expiredToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expiredToken);
        var current = await _access.GetAsync(cancellationToken);
        if (current.Value == expiredToken)
            _access.Reject(current);
        return await GetAccessTokenAsync(cancellationToken);
    }

    private async Task<QingTuiCredential> RenewAccessAsync(QingTuiCredential? previous, CancellationToken cancellationToken)
    {
        if (previous?.RefreshToken is { Length: > 0 } refresh && previous.RefreshTokenExpiresAt > _clock.GetUtcNow())
        {
            try
            {
                var started = _clock.GetUtcNow();
                return await RequestAsync("token.refresh", HttpMethod.Get, "/auth/autoRefreshToken", cancellationToken,
                    json => CreateCredential(json, "access_token", started, previous),
                    query: [new("refresh_token", refresh)], auth: QingTuiAuth.None);
            }
            catch (QingTuiException ex) when (ex.ErrorCode is 40402 or 40030 or 42002)
            {
                // 只有明确的刷新令牌无效或过期才回到首次签发。
            }
        }

        if (_lastIssue is long last)
        {
            var remaining = TimeSpan.FromSeconds(2) - _clock.GetElapsedTime(last);
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining, _clock, cancellationToken);
        }
        _lastIssue = _clock.GetTimestamp();
        var issued = _clock.GetUtcNow();
        return await RequestAsync("token.issue", HttpMethod.Get, "/v1/token", cancellationToken,
            json => CreateCredential(json, "access_token", issued),
            query: [new("grant_type", "client_credential"), new("appid", AppId), new("secret", _secret)],
            auth: QingTuiAuth.None);
    }

    private async Task<QingTuiCredential> RenewTicketAsync(QingTuiCredential? previous, CancellationToken cancellationToken)
    {
        var issued = _clock.GetUtcNow();
        return await RequestAsync("ticket.get", HttpMethod.Get, "/js/ticket/get", cancellationToken,
            json => CreateCredential(json, "ticket", issued), canRetry: true);
    }

    private static QingTuiCredential CreateCredential(JsonElement json, string field,
        DateTimeOffset issued, QingTuiCredential? previous = null)
    {
        var value = RequiredString(json, field);
        var seconds = Read<int>(RequiredProperty(json, "expires_in"));
        if (seconds <= 0 || value.Any(char.IsControl))
            throw InvalidResponse();
        var refresh = field == "access_token" && json.TryGetProperty("refresh_token", out _)
            ? RequiredString(json, "refresh_token") : previous?.RefreshToken;
        return new QingTuiCredential
        {
            Version = Guid.NewGuid().ToString("N"),
            Value = value,
            ExpiresAt = issued.AddSeconds(seconds),
            RefreshAfter = issued.AddSeconds(seconds - Math.Min(300, seconds * 0.2)),
            RefreshToken = refresh,
            RefreshTokenExpiresAt = refresh == previous?.RefreshToken ? previous?.RefreshTokenExpiresAt : issued.AddDays(30)
        };
    }
}
