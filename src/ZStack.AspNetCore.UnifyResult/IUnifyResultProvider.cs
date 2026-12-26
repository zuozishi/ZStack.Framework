namespace ZStack.AspNetCore.UnifyResult;

/// <summary>为当前请求构造可序列化的响应对象。HTTP 状态和响应头仍由宿主处理。</summary>
public interface IUnifyResultProvider
{
    /// <summary>使用已经筛选的字段创建响应。请勿将原始异常、请求值或凭据补入错误响应。</summary>
    object Create(UnifyResultContext context);
}

/// <summary>用于构造统一响应的公开字段。</summary>
/// <param name="StatusCode">实际 HTTP 状态码。</param>
/// <param name="Code">业务错误码或 HTTP 状态码。</param>
/// <param name="Success">请求是否成功。</param>
/// <param name="Result">成功时的业务数据。</param>
/// <param name="Message">可公开的消息。</param>
/// <param name="Extras">成功时的附加信息。</param>
/// <param name="TraceId">请求追踪标识。</param>
public sealed record UnifyResultContext(
    int StatusCode, int Code, bool Success, object? Result, string Message, object? Extras, string TraceId);

internal sealed class RESTfulResultProvider : IUnifyResultProvider
{
    public object Create(UnifyResultContext context) => new RESTfulResult<object?>
    {
        Code = context.Code,
        Success = context.Success,
        Result = context.Result,
        Message = context.Message,
        Extras = context.Extras,
        TraceId = context.TraceId
    };
}
