using Microsoft.AspNetCore.Http;

namespace ZStack.AspNetCore.UnifyResult;

internal sealed class UnifyProblemDetailsWriter : IProblemDetailsWriter
{
    public bool CanWrite(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        var status = problem.Status ?? context.HttpContext.Response.StatusCode;
        problem.Extensions.TryGetValue("code", out var code);
        return (status == 400 && (code is "validation_failed" || problem is HttpValidationProblemDetails) ||
                status == 500 && code is "internal_error" ||
                status is >= 400 and < 500 && problem is BusinessProblemDetails && code is int) &&
               ResultContract.GetMarker(context.HttpContext) is not null;
    }

    public ValueTask WriteAsync(ProblemDetailsContext context)
    {
        var http = context.HttpContext;
        var status = context.ProblemDetails.Status ?? http.Response.StatusCode;
        return new(ResultContract.WriteErrorAsync(http, ResultContract.GetMarker(http)!, status, context.ProblemDetails));
    }
}
