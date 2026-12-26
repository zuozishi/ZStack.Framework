using System.Text.Json.Serialization;

namespace ZStack.AspNetCore.UnifyResult;

/// <summary>默认统一响应。外层字段不受宿主的 JSON 命名策略和默认值忽略策略影响。</summary>
/// <typeparam name="T">成功响应的业务数据类型。</typeparam>
public sealed class RESTfulResult<T>
{
    /// <summary>业务错误码。没有业务码时取实际 HTTP 状态码。</summary>
    [JsonPropertyName("code"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Code { get; init; }

    /// <summary>HTTP 状态是否表示成功。</summary>
    [JsonPropertyName("success"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool Success { get; init; }

    /// <summary>成功时的业务数据。</summary>
    [JsonPropertyName("result"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public T? Result { get; init; }

    /// <summary>成功提示或可公开的错误消息。</summary>
    [JsonPropertyName("message"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string Message { get; init; } = string.Empty;

    /// <summary>分页等随本次成功响应发送的附加信息。</summary>
    [JsonPropertyName("extras"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public object? Extras { get; init; }

    /// <summary>请求追踪标识。</summary>
    [JsonPropertyName("traceId"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string TraceId { get; init; } = string.Empty;
}
