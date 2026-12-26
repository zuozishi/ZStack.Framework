using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace ZStack.AspNetCore.UnifyResult;

internal sealed record ResultContract(Type ProviderType, Type ModelType)
{
    internal static UnifyResultAttribute? GetMarker(HttpContext context)
    {
        var endpoint = context.GetEndpoint() ?? context.Features.Get<IExceptionHandlerFeature>()?.Endpoint;
        return endpoint?.Metadata.GetMetadata<NonUnifyAttribute>() is null
            ? endpoint?.Metadata.GetMetadata<UnifyResultAttribute>()
            : null;
    }

    internal static bool CanWrite(HttpContext context) =>
        !context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested &&
        context.Response.ContentLength is null && !HttpMethods.IsHead(context.Request.Method);

    internal static bool IsJson(string? contentType) =>
        string.IsNullOrEmpty(contentType) ||
        MediaTypeHeaderValue.TryParse(contentType, out var media) &&
        (media.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
         media.Suffix.Equals("json", StringComparison.OrdinalIgnoreCase));

    internal static bool AcceptsJson(HttpRequest request)
    {
        var accept = request.GetTypedHeaders().Accept;
        // 具体类型优先于通配符。即使 */* 可用，application/json;q=0 也明确排除了 JSON。
        return accept is not { Count: > 0 } || accept
            .Where(a => a.MatchesMediaType("application/json"))
            .OrderBy(a => a.MatchesAllTypes)
            .ThenBy(a => a.MatchesAllSubTypes)
            .ThenByDescending(a => a.Quality ?? 1)
            .FirstOrDefault() is { Quality: not 0 };
    }

    internal static bool IsSupportedStatus(int status) =>
        status is >= 200 and < 300 and not (204 or 205 or 206) or >= 400 and < 600 and not (401 or 403);

    internal bool CanWrap(Type type)
    {
        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        return type != typeof(void) && type != typeof(byte[]) &&
               definition != typeof(RESTfulResult<>) && definition != ModelType && !ModelType.IsAssignableFrom(type) &&
               !typeof(Stream).IsAssignableFrom(type) && !typeof(IResult).IsAssignableFrom(type) &&
               !typeof(IActionResult).IsAssignableFrom(type) &&
               definition != typeof(IAsyncEnumerable<>) &&
               !type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>));
    }

    internal static object Create(HttpContext http, UnifyResultAttribute marker, int status, object? value = null)
    {
        var success = status is >= 200 and < 300;
        var code = status;
        var message = success ? "success" : ReasonPhrases.GetReasonPhrase(status);
        if (message.Length == 0)
        {
            message = status < 500 ? "Client Error" : "Server Error";
        }

        // 只有显式标识的公开业务错误可覆盖通用字段。错误响应从不带出原对象、校验详情或附加信息。
        if (status is >= 400 and < 500 && value is BusinessProblemDetails problem &&
            problem.Extensions.TryGetValue("code", out var businessCode) && businessCode is int number)
        {
            code = number;
            message = problem.Detail ?? message;
        }

        var input = new UnifyResultContext(status, code, success, success ? PublicValue(value) : null, message,
            success ? PublicValue(http.Features.Get<ResultExtras>()?.Value) : null,
            Activity.Current?.Id ?? http.TraceIdentifier);
        var provider = http.RequestServices.GetRequiredKeyedService<IUnifyResultProvider>(marker.ProviderName);
        return provider.Create(input);
    }

    private static object? PublicValue(object? value) =>
        value is Exception or ProblemDetails or ModelStateDictionary or SerializableError ? null : value;

    internal static async Task WriteErrorAsync(
        HttpContext http, UnifyResultAttribute marker, int status, ProblemDetails? problem = null)
    {
        if (!CanWrite(http))
        {
            return;
        }

        http.Response.StatusCode = status;
        if (!AcceptsJson(http.Request))
        {
            return;
        }

        var body = Create(http, marker, status, problem);
        await http.Response.WriteAsJsonAsync(body, http.RequestAborted);
    }
}
