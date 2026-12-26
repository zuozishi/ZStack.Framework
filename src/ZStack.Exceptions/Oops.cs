using System.Net;

namespace ZStack.Exceptions;

/// <summary>应用异常工厂。所有方法都只构造异常，调用处使用 <c>throw</c> 抛出。</summary>
public static class Oops
{
    /// <summary>创建业务异常，分别指定业务错误码和 HTTP 状态。</summary>
    /// <param name="errorCode">对外稳定的业务错误码。</param>
    /// <param name="publicMessage">适合公开的非空文案。仅在 4xx 响应中可见。</param>
    /// <param name="statusCode">400 至 599 之间的 HTTP 状态，默认 400。</param>
    /// <param name="innerException">仅供内部诊断的原始异常。</param>
    /// <exception cref="ArgumentException">公开消息为 null、空串或空白。</exception>
    /// <exception cref="ArgumentOutOfRangeException">状态超出 400 至 599。</exception>
    public static AppException Business(
        int errorCode, string publicMessage, int statusCode = 400, Exception? innerException = null) =>
        new(errorCode, publicMessage, statusCode, innerException);

    /// <summary>创建 500 内部异常，消息仅供诊断。</summary>
    public static AppException Oh(string message) => new(500, message);

    /// <summary>创建 500 内部异常，保留诊断消息和原始异常。</summary>
    public static AppException Oh(string message, Exception? innerException) =>
        new(500, message, innerException);

    /// <summary>创建旧版 400 业务异常，消息仅供诊断。</summary>
    public static AppException Bah(string message) => new(400, message);

    /// <summary>创建旧版 400 业务异常，保留诊断消息和原始异常。</summary>
    public static AppException Bah(string message, Exception? innerException) =>
        new(400, message, innerException);

    /// <summary>保留旧版错误码和内部消息。400 至 599 以外的错误码对应状态 500。</summary>
    public static AppException Throw(int errorCode, string message) => new(errorCode, message);

    /// <summary>保留旧版错误码、内部消息和原始异常。</summary>
    public static AppException Throw(int errorCode, string message, Exception? innerException) =>
        new(errorCode, message, innerException);

    /// <summary>以 HTTP 状态作为旧版错误码，消息仅供诊断。</summary>
    public static AppException Throw(HttpStatusCode statusCode, string message) =>
        new((int)statusCode, message);

    /// <summary>以 HTTP 状态作为旧版错误码，保留诊断消息和原始异常。</summary>
    public static AppException Throw(HttpStatusCode statusCode, string message, Exception? innerException) =>
        new((int)statusCode, message, innerException);
}
