namespace ZStack.Exceptions;

/// <summary>
/// 应用异常。错误码和 HTTP 状态分别存储，面向客户端的消息只读取 <see cref="PublicMessage"/>。
/// </summary>
public class AppException : Exception
{
    /// <summary>创建错误码为 0、无公开消息的内部异常。</summary>
    public AppException() { }

    /// <summary>创建错误码为 500 的内部异常。</summary>
    public AppException(string message) : this(500, message) { }

    /// <summary>保留旧版错误码和诊断消息。400 至 599 的错误码同时用作状态码。</summary>
    public AppException(int errorCode, string message) : this(errorCode, message, null) { }

    /// <summary>保留旧版错误码、诊断消息和原始异常。消息仅供内部使用。</summary>
    public AppException(int errorCode, string message, Exception? innerException)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        ErrorMessage = message;
        StatusCode = errorCode is >= 400 and <= 599 ? errorCode : 500;
    }

    internal AppException(int errorCode, string publicMessage, int statusCode, Exception? innerException)
        : this(errorCode, publicMessage, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicMessage);
        ArgumentOutOfRangeException.ThrowIfLessThan(statusCode, 400);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(statusCode, 599);

        StatusCode = statusCode;
        PublicMessage = statusCode < 500 ? publicMessage : null;
    }

    /// <summary>业务或旧版错误码，取值独立于 HTTP 状态。</summary>
    public int ErrorCode { get; }

    /// <summary>兼容旧调用的诊断消息，可能含有内部数据。</summary>
    public string ErrorMessage { get; } = string.Empty;

    /// <summary>建议的 HTTP 错误状态，默认 500。Web 适配器统一处理 5xx。</summary>
    public int StatusCode { get; } = 500;

    /// <summary>调用方显式允许公开的 4xx 消息，其他情况为 null。</summary>
    public string? PublicMessage { get; }
}
