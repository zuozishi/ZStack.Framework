using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace ZStack.QingTui;

/// <summary>网页授权登录返回的用户标识。OpenId 只能在本应用内使用。</summary>
public sealed class QingTuiLoginUser
{
    /// <summary>本应用的使用者 ID。</summary>
    public required string OpenId { get; init; }
    /// <summary>登录名称。</summary>
    public string? Username { get; init; }
    /// <summary>对于不同应用类型，可能对应 UserId 或 UnionId。</summary>
    public string? Uid { get; init; }
    /// <summary>同一应用的跨企业标识。</summary>
    public string? UnionId { get; init; }
    /// <summary>头像。</summary>
    public string? Avatar { get; init; }
    /// <summary>所在企业标识。</summary>
    public string? DomainId { get; init; }
    /// <summary>企业用户标识。</summary>
    public string? UserId { get; init; }
    /// <summary>平台角色值。</summary>
    public int? Role { get; init; }
    /// <summary>企业管理员标记。</summary>
    [JsonPropertyName("is_domain_manager")]
    public bool? IsDomainManager { get; init; }
    /// <summary>应用管理员标记。</summary>
    [JsonPropertyName("is_app_manager")]
    public bool? IsAppManager { get; init; }
}

/// <summary>传给 qt.config 的签名参数。前端另行提供所需的 jsApiList。</summary>
public sealed record QingTuiJsSignature(string AppId, long Timestamp, string NonceStr, string Signature);

public sealed partial class QingTuiClient
{
    /// <summary>为可信来源下的登录回调地址生成轻推网页授权入口。</summary>
    public Uri GetAuthorizationUri(string redirectUri)
    {
        CheckWebAddress(redirectUri, _origins);
        return BuildUri(_host, "/v1/oauth2/authorize", [new("appid", AppId), new("redirect_uri", redirectUri)]);
    }

    /// <summary>使用一次性 qt_code 获取用户身份。此请求不携带应用访问令牌，也不自动重试。</summary>
    public async Task<QingTuiLoginUser> GetLoginUserInfoAsync(string qtCode, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(qtCode);
        return await RequestAsync("web.login", HttpMethod.Get, "/v1/oauth2/userinfo", cancellationToken,
            static result =>
            {
                RequiredString(result, "openid");
                return Read<QingTuiLoginUser>(result);
            },
            query: [new("appid", AppId), new("grant_type", "client_credential"), new("qt_code", qtCode), new("secret", _secret)],
            auth: QingTuiAuth.None);
    }

    /// <summary>对可信来源的原始页面地址签名。保留查询串、大小写和已有转义，仅去掉 URL 片段。</summary>
    public async Task<QingTuiJsSignature> GetJsSignatureAsync(string originUrl, CancellationToken cancellationToken = default)
    {
        CheckWebAddress(originUrl, _origins);
        using var activity = QingTuiTracing.Source.StartActivity("QingTui.Sign");
        try
        {
            var ticket = await GetJsApiTicketAsync(cancellationToken);
            var signature = SignPage(originUrl, ticket);
            activity?.SetStatus(ActivityStatusCode.Ok);
            return signature;
        }
        catch (Exception error)
        {
            QingTuiTracing.Fail(activity, error);
            throw;
        }
    }

    private QingTuiJsSignature SignPage(string originUrl, string ticket)
    {
        var timestamp = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        var nonce = Guid.NewGuid().ToString("N");
        var fragment = originUrl.IndexOf('#');
        string url = fragment == -1 ? originUrl : originUrl[..fragment];
        var input = $"jsapi_ticket={ticket}&noncestr={nonce}&timestamp={timestamp.ToString(CultureInfo.InvariantCulture)}&url={url}";
        // 轻推 JSAPI 的固定签名协议。
        var signature = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(input)));
        return new QingTuiJsSignature(AppId, timestamp, nonce, signature);
    }

    internal static void CheckWebAddress(string url, HashSet<string> origins)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || url.Contains('\\') || url.Any(char.IsWhiteSpace) || url.Any(char.IsControl) ||
            !origins.Contains(uri.GetLeftPart(UriPartial.Authority)))
            throw new ArgumentException("网页地址必须来自已登记的 HTTPS 来源。", nameof(url));
    }
}
