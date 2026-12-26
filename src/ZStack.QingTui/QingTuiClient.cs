using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZStack.QingTui;

/// <summary>轻推请求失败的来源。</summary>
public enum QingTuiFailure
{
    /// <summary>网络、超时或 HTTP 错误。写入结果可能未知。</summary>
    Transport,
    /// <summary>平台返回了非零业务码。</summary>
    Platform,
    /// <summary>响应缺少必要字段或格式不符。</summary>
    InvalidResponse,
    /// <summary>凭据存储、协调或刷新超时。</summary>
    Credentials
}

/// <summary>只暴露诊断分类、HTTP 状态和平台错误码。不会带出请求地址或原始报文。</summary>
public sealed class QingTuiException : Exception
{
    internal QingTuiException(QingTuiFailure failure, HttpStatusCode? status = null, int? code = null)
        : base($"轻推请求失败（{failure}，HTTP {(int?)status}，业务码 {code}）。")
    {
        Failure = failure;
        StatusCode = status;
        ErrorCode = code;
    }

    /// <summary>错误来源。</summary>
    public QingTuiFailure Failure { get; }
    /// <summary>可用时返回 HTTP 状态。</summary>
    public HttpStatusCode? StatusCode { get; }
    /// <summary>平台 errcode 或 code。</summary>
    public int? ErrorCode { get; }
}

internal enum QingTuiAuth { None, Query, Bearer }

/// <summary>一个应用的轻推客户端。可在多个作用域间共享，生命周期由宿主管理。</summary>
public sealed partial class QingTuiClient
{
    private readonly HttpClient _http;
    private readonly Uri _host;
    private readonly Uri _alternateHost;
    private readonly string _secret;
    private readonly HashSet<string> _origins;
    private readonly TimeProvider _clock;
    private readonly CredentialSlot _access;
    private readonly CredentialSlot _ticket;

    private static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>构造独立客户端。调用方持有 HTTP 客户端，须关闭自动重定向、敏感日志和自动重试。</summary>
    public QingTuiClient(QingTuiClientOptions options, HttpClient httpClient,
        IQingTuiCredentialStore? store = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.AppId);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Secret);
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _clock = timeProvider ?? TimeProvider.System;
        _host = ValidateHost(options.Host ?? QingTuiOptions.DefaultHost);
        _alternateHost = ValidateHost(options.AlternateHost ?? (_host.AbsoluteUri == QingTuiOptions.DefaultHost + "/"
            ? "https://open.qingtui.cn" : _host.AbsoluteUri));
        _secret = options.Secret;
        ArgumentNullException.ThrowIfNull(options.TrustedWebOrigins);
        _origins = new(options.TrustedWebOrigins.Select(ValidateOrigin), StringComparer.OrdinalIgnoreCase);
        AppId = options.AppId;
        DisplayName = options.DisplayName;
        store ??= new MemoryCredentialStore();
        var scope = CredentialSlot.MakeScope(_host.AbsoluteUri, AppId, _secret);
        _access = new CredentialSlot(scope, "access", store, _clock, RenewAccessAsync);
        _ticket = new CredentialSlot(scope, "ticket", store, _clock, RenewTicketAsync);
    }

    /// <summary>应用 ID。</summary>
    public string AppId { get; }

    /// <summary>应用显示名称。</summary>
    public string DisplayName { get; }

    internal static Uri ValidateHost(string host)
    {
        if (!Uri.TryCreate(host, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            host.Contains('\\') || host.Any(char.IsControl) || host.Any(char.IsWhiteSpace))
            throw new ArgumentException("轻推地址必须为不含用户信息、查询或片段的 HTTPS 地址。", nameof(host));
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    internal static string ValidateOrigin(string origin)
    {
        var uri = ValidateHost(origin);
        if (uri.AbsolutePath != "/")
            throw new ArgumentException("可信来源只能包含协议、主机和端口。", nameof(origin));
        return uri.GetLeftPart(UriPartial.Authority);
    }

    internal static Uri BuildUri(Uri host, string path, IEnumerable<KeyValuePair<string, string?>>? query)
    {
        var address = new Uri(host, path.TrimStart('/'));
        if (query is null)
            return address;
        var pairs = query.Where(x => x.Value is not null)
            .Select(x => Uri.EscapeDataString(x.Key) + "=" + Uri.EscapeDataString(x.Value!));
        return new UriBuilder(address) { Query = string.Join("&", pairs) }.Uri;
    }

    private Task CommandAsync(string operation, HttpMethod method, string path, CancellationToken cancellationToken,
        HttpContent content) => RequestAsync(operation, method, path, cancellationToken, static _ => true,
            content, requireCode: true);

    // 同一次业务调用中的凭据获取、一次受控重试和最终字段校验属于同一个跨度。
    private async Task<T> RequestAsync<T>(string operation, HttpMethod method, string path, CancellationToken cancellationToken,
        Func<JsonElement, T> read,
        HttpContent? content = null, IEnumerable<KeyValuePair<string, string?>>? query = null,
        QingTuiAuth auth = QingTuiAuth.Query, bool canRetry = false, bool requireCode = false, bool useAlternateHost = false,
        string? messageType = null, string? recipient = null)
    {
        using var owned = content;
        using var activity = QingTuiTracing.StartRequest(operation, method, messageType, recipient);
        try
        {
            var response = await RequestCoreAsync(method, path, cancellationToken, content, query,
                auth, canRetry, requireCode, useAlternateHost, activity);
            var result = read(response);
            QingTuiTracing.Complete(activity, result);
            return result;
        }
        catch (Exception error)
        {
            QingTuiTracing.Fail(activity, error);
            throw;
        }
    }

    private async Task<JsonElement> RequestCoreAsync(HttpMethod method, string path, CancellationToken cancellationToken,
        HttpContent? content, IEnumerable<KeyValuePair<string, string?>>? query,
        QingTuiAuth auth, bool canRetry, bool requireCode, bool useAlternateHost, Activity? activity)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parameters = query?.ToArray() ?? [];
        var streaming = content?.Headers.ContentType?.MediaType == "application/x-ndjson";
        for (int attempt = 0; ; attempt++)
        {
            var credential = auth == QingTuiAuth.None ? null : await _access.GetAsync(cancellationToken);
            var args = auth == QingTuiAuth.Query
                ? parameters.Append(new KeyValuePair<string, string?>("access_token", credential!.Value))
                : parameters.AsEnumerable();

            try
            {
                using var request = new HttpRequestMessage(method, BuildUri(useAlternateHost ? _alternateHost : _host, path, args))
                {
                    Content = content
                };
                if (auth == QingTuiAuth.Bearer)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential!.Value);
                if (streaming)
                {
                    request.Version = HttpVersion.Version11;
                    request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
                    request.Headers.TransferEncodingChunked = true;
                }
                return await SendAsync(_http, request, requireCode, streaming, cancellationToken, activity);
            }
            catch (QingTuiException ex) when (credential is not null && ex.ErrorCode is 42001 or 42403)
            {
                _access.Reject(credential);
                if (!canRetry || method != HttpMethod.Get || content is not null || attempt != 0)
                    throw;
                activity?.SetTag("zstack.qingtui.retry_count", 1);
                activity?.SetTag("zstack.qingtui.retry_code", ex.ErrorCode);
                activity?.SetTag("http.response.status_code", null);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                throw InvalidResponse();
            }
        }
    }

    internal static async Task<JsonElement> SendAsync(HttpClient client, HttpRequestMessage request,
        bool requireCode, bool streaming, CancellationToken cancellationToken, Activity? activity)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(streaming ? TimeSpan.FromMinutes(6) : TimeSpan.FromSeconds(60));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            activity?.SetTag("http.response.status_code", (int)response.StatusCode);
            if (!response.IsSuccessStatusCode)
                throw new QingTuiException(QingTuiFailure.Transport, response.StatusCode);
            await response.Content.LoadIntoBufferAsync(16 * 1024 * 1024, timeout.Token);
            var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
            if (streaming && bytes.Length == 0)
                return default;
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw InvalidResponse();
            var hasCode = false;
            foreach (var property in root.EnumerateObject())
            {
                if (!property.NameEquals("errcode") && !property.NameEquals("code"))
                    continue;
                if (!int.TryParse(property.Value.ToString(), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var code))
                    throw InvalidResponse();
                if (code != 0)
                    throw new QingTuiException(QingTuiFailure.Platform, response.StatusCode, code);
                hasCode = true;
            }
            if (requireCode && !hasCode)
                throw InvalidResponse();
            return root.Clone();
        }
        catch (QingTuiException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (JsonException) { throw InvalidResponse(); }
        catch (Exception)
        {
            // HttpRequestException 及自定义处理器异常可能含完整查询串。
            throw new QingTuiException(QingTuiFailure.Transport);
        }
    }

    internal static HttpContent JsonBody<T>(T value) => JsonContent.Create(value, options: WireOptions);

    internal static T Read<T>(JsonElement value)
    {
        try
        {
            return value.Deserialize<T>(WireOptions) ?? throw InvalidResponse();
        }
        catch (JsonException) { throw InvalidResponse(); }
        catch (FormatException) { throw InvalidResponse(); }
        catch (ArgumentOutOfRangeException) { throw InvalidResponse(); }
    }

    internal static JsonElement RequiredProperty(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
        property.ValueKind != JsonValueKind.Null ? property : throw InvalidResponse();

    internal static string RequiredString(JsonElement value, string name)
    {
        var property = RequiredProperty(value, name);
        return property.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(property.GetString())
            ? property.GetString()! : throw InvalidResponse();
    }

    internal static QingTuiException InvalidResponse() => new(QingTuiFailure.InvalidResponse);
}
