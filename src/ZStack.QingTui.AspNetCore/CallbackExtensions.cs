using System.Buffers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.QingTui.AspNetCore;

/// <summary>由宿主显式映射轻推回调，处理委托使用每次新投递独立的服务作用域。</summary>
public static class CallbackExtensions
{
    /// <summary>在一条固定路径接收 GET 校验和 POST 消息，处理成功后返回 200。</summary>
    public static IEndpointConventionBuilder MapZStackQingTuiMessages(this IEndpointRouteBuilder endpoints,
        string path, QingTuiMessageCallbackOptions options,
        Func<QingTuiUserMessage, IServiceProvider, CancellationToken, Task> handler)
    {
        Validate(endpoints, path, options);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(options.Codec);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.VerificationToken);
        if (options.TimestampTolerance <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options.TimestampTolerance));
        }
        if (options.ProcessingTimeout >= TimeSpan.FromSeconds(5))
        {
            throw new ArgumentOutOfRangeException(nameof(options.ProcessingTimeout));
        }

        var dispatcher = new Dispatcher<QingTuiUserMessage>(endpoints.ServiceProvider, handler);
        return endpoints.MapMethods(path, [HttpMethods.Get, HttpMethods.Post], context =>
            ReceiveAsync(context, options, dispatcher));
    }

    /// <summary>显式映射智能助理 POST 验证和事件通知。始终要求宿主认证并满足具名授权策略。</summary>
    public static IEndpointConventionBuilder MapZStackQingTuiEvents(this IEndpointRouteBuilder endpoints,
        string path, QingTuiEventCallbackOptions options,
        Func<QingTuiAssistantEvent, IServiceProvider, CancellationToken, Task> handler)
    {
        Validate(endpoints, path, options);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.AuthorizationPolicy);
        var registrations = endpoints.ServiceProvider.GetRequiredService<IServiceProviderIsService>();
        if (!registrations.IsService(typeof(IAuthorizationService)))
        {
            throw new InvalidOperationException("请先注册认证和授权服务。");
        }

        var dispatcher = new Dispatcher<QingTuiAssistantEvent>(endpoints.ServiceProvider, handler);
        return endpoints.MapPost(path, context => ReceiveEventAsync(context, options, dispatcher))
            .RequireAuthorization(options.AuthorizationPolicy);
    }

    private static void Validate(IEndpointRouteBuilder endpoints, string path, QingTuiCallbackOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!path.StartsWith('/') || path.Split('/').Skip(1).Any(segment =>
            segment.Length == 0 || segment.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')))
        {
            throw new ArgumentException("回调地址需要独立的绝对路径，例如 /hooks/orders。", nameof(path));
        }
    }

    private static async Task ReceiveAsync(HttpContext context, QingTuiMessageCallbackOptions options,
        Dispatcher<QingTuiUserMessage> dispatcher)
    {
        var request = context.Request;
        var challenge = HttpMethods.IsGet(request.Method);
        using var deadline = Deadline(context, challenge ? TimeSpan.FromSeconds(9) : options.ProcessingTimeout);
        var cancellation = deadline.Token;
        try
        {
            var ciphertext = challenge
                ? MessageSignature.Query(request, "echostr")
                : options.Codec.ReadCiphertext(await ReadBodyAsync(request, options.MaxRequestBytes, cancellation));
            if (!MessageSignature.Verify(request, ciphertext, options, dispatcher.Clock))
            {
                Respond(context, StatusCodes.Status403Forbidden);
                return;
            }

            var plaintext = options.Codec.Decrypt(ciphertext, challenge);
            cancellation.ThrowIfCancellationRequested();
            if (challenge)
            {
                // GET 与 POST 使用相同签名算法。绝不把签名过的消息对象作为验证串反射给请求方。
                if (string.IsNullOrWhiteSpace(plaintext) || plaintext.AsSpan().TrimStart()[0] is '{' or '[')
                {
                    Respond(context, StatusCodes.Status403Forbidden);
                    return;
                }
                await EchoAsync(context, Encoding.UTF8.GetBytes(plaintext), "text/plain", cancellation);
                return;
            }

            var message = new QingTuiUserMessage(JsonElement.Parse(plaintext, Payload.Options));
            var key = new QingTuiDeliveryId(message.AppId, message.DomainId, false, message.MessageId);
            await dispatcher.DeliverAsync(context, options, key, message, cancellation);
        }
        catch (Exception e) when (!context.Response.HasStarted)
        {
            Reject(context, e, cancellation);
        }
    }

    private static async Task ReceiveEventAsync(HttpContext context, QingTuiEventCallbackOptions options,
        Dispatcher<QingTuiAssistantEvent> dispatcher)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null ||
            !context.User.Identities.Any(i => i.IsAuthenticated))
        {
            Respond(context, StatusCodes.Status403Forbidden);
            return;
        }

        using var deadline = Deadline(context, options.ProcessingTimeout);
        var cancellation = deadline.Token;
        var started = dispatcher.Clock.GetTimestamp();
        try
        {
            var bytes = await ReadBodyAsync(context.Request, options.MaxRequestBytes, cancellation);
            var body = JsonElement.Parse(bytes.Span, Payload.Options);
            if (body.TryGetProperty("CHALLENGE", out _))
            {
                _ = body.RequireString("CHALLENGE");
                if (body.GetPropertyCount() != 1)
                {
                    Respond(context, StatusCodes.Status400BadRequest);
                    return;
                }
                var budget = TimeSpan.FromMilliseconds(900) - dispatcher.Clock.GetElapsedTime(started);
                if (budget <= TimeSpan.Zero)
                {
                    Respond(context, StatusCodes.Status503ServiceUnavailable);
                    return;
                }
                deadline.CancelAfter(budget);
                await EchoAsync(context, bytes, "application/json", cancellation);
                return;
            }
            var notification = new QingTuiAssistantEvent(body);
            var key = new QingTuiDeliveryId(notification.AppId, notification.DomainId, true, notification.EventId);
            await dispatcher.DeliverAsync(context, options, key, notification, cancellation);
        }
        catch (Exception e) when (!context.Response.HasStarted)
        {
            Reject(context, e, cancellation);
        }
    }

    private static CancellationTokenSource Deadline(HttpContext context, TimeSpan budget)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        var source = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        source.CancelAfter(budget);
        return source;
    }

    private static void Reject(HttpContext context, Exception exception, CancellationToken cancellation)
    {
        var code = cancellation.IsCancellationRequested
            ? StatusCodes.Status503ServiceUnavailable
            : exception is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge }
                ? StatusCodes.Status413PayloadTooLarge
                : StatusCodes.Status400BadRequest;
        Respond(context, code);
    }

    private static void Respond(HttpContext context, int statusCode)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentLength = 0;
    }

    private static async Task EchoAsync(HttpContext context, ReadOnlyMemory<byte> bytes, string contentType,
        CancellationToken cancellation)
    {
        context.Response.ContentType = contentType + "; charset=utf-8";
        context.Response.ContentLength = bytes.Length;
        await context.Response.Body.WriteAsync(bytes, cancellation);
    }

    private static async Task<ReadOnlyMemory<byte>> ReadBodyAsync(HttpRequest request, int limit,
        CancellationToken cancellation)
    {
        if (request.ContentLength > limit)
        {
            throw new BadHttpRequestException("回调内容过大。", StatusCodes.Status413PayloadTooLarge);
        }
        using var body = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            int count;
            while ((count = await request.Body.ReadAsync(buffer, cancellation)) > 0)
            {
                if (body.Length + count > limit)
                {
                    throw new BadHttpRequestException("回调内容过大。", StatusCodes.Status413PayloadTooLarge);
                }
                body.Write(buffer, 0, count);
            }
            return body.GetBuffer().AsMemory(0, (int)body.Length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private sealed class Dispatcher<T>(IServiceProvider services,
        Func<T, IServiceProvider, CancellationToken, Task> handler)
    {
        internal TimeProvider Clock { get; } = services.GetService<TimeProvider>() ?? TimeProvider.System;
        private readonly IQingTuiCallbackInbox _inbox = services.GetService<IQingTuiCallbackInbox>() ??
            new QingTuiMemoryInbox(clock: services.GetService<TimeProvider>());
        private readonly IServiceScopeFactory _scopes = services.GetRequiredService<IServiceScopeFactory>();

        internal async Task DeliverAsync(HttpContext context, QingTuiCallbackOptions options,
            QingTuiDeliveryId id, T data, CancellationToken cancellation)
        {
            if (options.AppId != id.AppId || (options.DomainId is not null && options.DomainId != id.DomainId))
            {
                Respond(context, StatusCodes.Status403Forbidden);
                return;
            }

            // 忽略取消的处理器也必须等到真正结束才能释放作用域、判定成功或再次执行。
            var delivered = await DispatchAsync(id, data, cancellation).WaitAsync(cancellation);
            Respond(context, delivered ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        }

        private async Task<bool> DispatchAsync(QingTuiDeliveryId id, T data, CancellationToken cancellation)
        {
            await Task.Yield();
            try
            {
                await _inbox.DispatchAsync(id, async token =>
                {
                    token.ThrowIfCancellationRequested();
                    await using var scope = _scopes.CreateAsyncScope();
                    await handler(data, scope.ServiceProvider, token);
                }, cancellation);
                return true;
            }
            catch (Exception)
            {
                // 用户回调及持久化异常可能带有凭据和业务正文，不能把原始异常交给 HTTP 异常管道。
                return false;
            }
        }
    }
}
