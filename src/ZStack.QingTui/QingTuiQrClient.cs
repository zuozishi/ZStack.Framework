using System.Diagnostics;
using System.Text.Json;

namespace ZStack.QingTui;

/// <summary>已获开通权限的扫码登录应用。与轻应用 AppId 和应用访问令牌分别配置。</summary>
public sealed class QingTuiQrClient
{
    private readonly HttpClient _http;
    private readonly string _clientId;
    private readonly string _secret;
    private readonly Uri _host;
    private readonly HashSet<string> _origins;

    /// <summary>创建独立扫码登录客户端。HTTP 客户端由调用方持有，必须关闭重定向、敏感日志和重试。</summary>
    public QingTuiQrClient(HttpClient httpClient, string clientId, string secret, IEnumerable<string> trustedWebOrigins,
        string host = "https://open.qingtui.cn")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        ArgumentNullException.ThrowIfNull(trustedWebOrigins);
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _clientId = clientId;
        _secret = secret;
        _host = QingTuiClient.ValidateHost(host);
        _origins = new(trustedWebOrigins.Select(QingTuiClient.ValidateOrigin), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>生成扫码授权页面地址。宿主应将回调绑定至发起扫码的会话。</summary>
    public Uri GetLoginUri(string redirectUri)
    {
        QingTuiClient.CheckWebAddress(redirectUri, _origins);
        return QingTuiClient.BuildUri(_host, "/pages/oauth/qrcode",
            [new("client_id", _clientId), new("redirect_uri", redirectUri)]);
    }

    /// <summary>仅兑换一次授权码。</summary>
    public Task<QingTuiQrSession> ExchangeAsync(string code, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return ExchangeCoreAsync("/oauth/token", [new("client_id", _clientId), new("secret", _secret), new("code", code)],
            null, cancellationToken);
    }

    /// <summary>轮换用户访问令牌和刷新令牌。请用返回的新会话替换旧会话。</summary>
    public Task<QingTuiQrSession> RefreshAsync(QingTuiQrSession session, CancellationToken cancellationToken = default)
    {
        ValidateSession(session);
        return ExchangeCoreAsync("/oauth/token/refresh", [new("refresh_token", session.RefreshToken)], session.OpenId, cancellationToken);
    }

    /// <summary>请求已授权用户的资料。</summary>
    public async Task<QingTuiQrUser> GetUserAsync(QingTuiQrSession session, CancellationToken cancellationToken = default)
    {
        ValidateSession(session);
        return await RequestAsync("qr.user", "/oauth/user/info",
            [new("client_id", _clientId), new("open_id", session.OpenId), new("access_token", session.AccessToken)],
            static json =>
            {
                QingTuiClient.RequiredString(json, "name");
                return QingTuiClient.Read<QingTuiQrUser>(json);
            }, cancellationToken);
    }

    private Task<QingTuiQrSession> ExchangeCoreAsync(string path, KeyValuePair<string, string?>[] query,
        string? expectedOpenId, CancellationToken cancellationToken) =>
        RequestAsync(expectedOpenId is null ? "qr.exchange" : "qr.refresh", path, query, json =>
        {
            var openId = QingTuiClient.RequiredString(json, "open_id");
            if (expectedOpenId is not null && expectedOpenId != openId)
                throw QingTuiClient.InvalidResponse();
            return new QingTuiQrSession(_clientId, _host, openId,
                QingTuiClient.RequiredString(json, "access_token"), QingTuiClient.RequiredString(json, "refresh_token"));
        }, cancellationToken);

    private async Task<T> RequestAsync<T>(string operation, string path, KeyValuePair<string, string?>[] query,
        Func<JsonElement, T> read, CancellationToken cancellationToken)
    {
        using var activity = QingTuiTracing.StartRequest(operation, HttpMethod.Get);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, QingTuiClient.BuildUri(_host, path, query));
            var json = await QingTuiClient.SendAsync(_http, request, false, false, cancellationToken, activity);
            var result = read(json);
            activity?.SetStatus(ActivityStatusCode.Ok);
            return result;
        }
        catch (Exception error)
        {
            QingTuiTracing.Fail(activity, error);
            throw;
        }
    }

    private void ValidateSession(QingTuiQrSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.ClientId != _clientId || session.Host != _host)
            throw new ArgumentException("扫码会话与应用不匹配。", nameof(session));
    }
}

/// <summary>用户扫码会话。只保存在服务端，不能作为网页响应或日志参数。</summary>
public sealed class QingTuiQrSession
{
    internal QingTuiQrSession(string clientId, Uri host, string openId, string accessToken, string refreshToken)
    {
        ClientId = clientId;
        Host = host;
        OpenId = openId;
        AccessToken = accessToken;
        RefreshToken = refreshToken;
    }

    internal string ClientId { get; }
    internal Uri Host { get; }
    /// <summary>扫码用户标识。</summary>
    public string OpenId { get; }
    /// <summary>单用户访问令牌。</summary>
    public string AccessToken { get; }
    /// <summary>扫码会话刷新凭证。</summary>
    public string RefreshToken { get; }
}

/// <summary>扫码用户的公开信息。</summary>
public sealed record QingTuiQrUser(string Name, string? Avatar);
