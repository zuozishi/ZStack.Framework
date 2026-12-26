using Microsoft.AspNetCore.Http;

namespace ZStack.AspNetCore;

/// <summary>读取当前请求的路由元数据和 WebSocket 状态。</summary>
public static class HttpContextExtensions
{
    /// <summary>返回端点上优先级最高的匹配元数据，未匹配路由时返回 null。</summary>
    public static T? GetMetadata<T>(this HttpContext context) where T : class
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.GetEndpoint()?.Metadata.GetMetadata<T>();
    }

    /// <summary>只使用 ASP.NET Core 的握手判定，不按路径猜测。</summary>
    public static bool IsWebSocketRequest(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.WebSockets.IsWebSocketRequest;
    }
}
