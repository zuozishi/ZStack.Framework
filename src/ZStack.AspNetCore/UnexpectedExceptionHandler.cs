using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;

namespace ZStack.AspNetCore;

internal sealed class UnexpectedExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (context.Response.HasStarted || context.RequestAborted.IsCancellationRequested ||
            cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = ApiProblems.InternalError(context)
        });

        // 客户端不接受 JSON 时也已处理该异常，保留 500 和空正文。
        return true;
    }
}
