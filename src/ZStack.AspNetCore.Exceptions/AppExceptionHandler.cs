using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using ZStack.Exceptions;

namespace ZStack.AspNetCore.Exceptions;

internal sealed class AppExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not AppException { StatusCode: >= 400 and < 500 } error ||
            context.Response.HasStarted || context.RequestAborted.IsCancellationRequested ||
            cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var problems = context.RequestServices.GetRequiredService<IProblemDetailsService>();
        var title = ReasonPhrases.GetReasonPhrase(error.StatusCode);
        context.Response.StatusCode = error.StatusCode;
        await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new BusinessProblemDetails
            {
                Type = "about:blank",
                Title = string.IsNullOrEmpty(title) ? "Client Error" : title,
                Status = error.StatusCode,
                Detail = error.PublicMessage,
                Extensions =
                {
                    ["code"] = error.ErrorCode,
                    ["traceId"] = Activity.Current?.Id ?? context.TraceIdentifier
                }
            }
        });

        // 无可接受的输出格式时仍保留 4xx 和空正文，阻止通用处理器改写为 500。
        return true;
    }
}
