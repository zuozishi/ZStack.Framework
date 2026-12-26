using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ZStack.AspNetCore;

internal static class ApiProblems
{
    public static ProblemDetails ValidationFailed(HttpContext context) =>
        Create(context, StatusCodes.Status400BadRequest, "Bad Request", "validation_failed");

    public static ProblemDetails InternalError(HttpContext context) =>
        Create(context, StatusCodes.Status500InternalServerError, "Internal Server Error", "internal_error");

    private static ProblemDetails Create(HttpContext context, int status, string title, string code) => new()
    {
        Type = "about:blank",
        Title = title,
        Status = status,
        Extensions =
        {
            ["code"] = code,
            ["traceId"] = Activity.Current?.Id ?? context.TraceIdentifier
        }
    };
}
