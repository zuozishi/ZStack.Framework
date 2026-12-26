using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.AspNetCore.UnifyResult;

internal static class MinimalResultFilter
{
    internal static EndpointFilterDelegate Create(EndpointFilterFactoryContext _, EndpointFilterDelegate next) =>
        context => InvokeAsync(context, next);

    private static async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var original = await next(context);
        var http = context.HttpContext;
        if (original is null or string || ResultContract.GetMarker(http) is not { } marker ||
            !ResultContract.CanWrite(http) || !ResultContract.IsJson(http.Response.ContentType))
        {
            return original;
        }

        var result = original is INestedHttpResult nested && original.GetType().Assembly == typeof(Ok<>).Assembly
            ? nested.Result : original;
        var status = (result as IStatusCodeHttpResult)?.StatusCode ?? http.Response.StatusCode;
        if (!ResultContract.IsSupportedStatus(status))
        {
            return original;
        }

        var contract = http.RequestServices.GetRequiredKeyedService<ResultContract>(marker.ProviderName);
        if (result is not IResult)
        {
            if (!contract.CanWrap(result.GetType()))
            {
                return original;
            }
            return status >= 400
                ? new ErrorResult(marker, status, result as ProblemDetails)
                : ResultContract.Create(http, marker, status, result);
        }

        if (result is ValidationProblem or ProblemHttpResult)
        {
            var problem = result is ProblemHttpResult response ? response.ProblemDetails : null;
            return new ErrorResult(marker, status, problem);
        }

        if (result is not IValueHttpResult { Value: { } value } ||
            result is IContentTypeHttpResult content && !ResultContract.IsJson(content.ContentType) ||
            !contract.CanWrap(value.GetType()))
        {
            return original;
        }

        // 只处理内置的 JSON 结果。保留第三方 IResult 的执行逻辑和非 JSON 流式传输。
        var type = result.GetType();
        if (type.Assembly != typeof(Ok<>).Assembly || !type.IsGenericType || type.GenericTypeArguments.Length != 1)
        {
            return original;
        }
        var adapter = (IMinimalResultAdapter)http.RequestServices.GetRequiredService(
            typeof(MinimalResultAdapter<>).MakeGenericType(type.GenericTypeArguments));
        return adapter.Wrap(result, http, marker, status, value);
    }
}

internal sealed class ErrorResult(UnifyResultAttribute marker, int status, ProblemDetails? problem = null) : IResult
{
    public Task ExecuteAsync(HttpContext context) => ResultContract.WriteErrorAsync(context, marker, status, problem);
}

internal interface IMinimalResultAdapter
{
    object Wrap(object result, HttpContext http, UnifyResultAttribute marker, int status, object value);
}

internal sealed class MinimalResultAdapter<T> : IMinimalResultAdapter
{
    public object Wrap(object result, HttpContext http, UnifyResultAttribute marker, int status, object value)
    {
        object Body() => ResultContract.Create(http, marker, status, value);
        return result switch
        {
            Created<T> created => TypedResults.Created(created.Location, Body()),
            Accepted<T> accepted => TypedResults.Accepted(accepted.Location, Body()),
            CreatedAtRoute<T> created => TypedResults.CreatedAtRoute(Body(), created.RouteName, created.RouteValues),
            AcceptedAtRoute<T> accepted => TypedResults.AcceptedAtRoute(Body(), accepted.RouteName, accepted.RouteValues),
            JsonHttpResult<T> when status >= 400 => new ErrorResult(marker, status, value as ProblemDetails),
            JsonHttpResult<T> json => TypedResults.Json(Body(), json.JsonSerializerOptions, json.ContentType, status),
            Ok<T> => TypedResults.Json(Body(), statusCode: status),
            BadRequest<T> or Conflict<T> or NotFound<T> or UnprocessableEntity<T> =>
                new ErrorResult(marker, status, value as ProblemDetails),
            _ => result
        };
    }
}
