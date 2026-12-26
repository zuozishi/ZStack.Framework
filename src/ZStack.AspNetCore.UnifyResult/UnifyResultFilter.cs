using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.AspNetCore.UnifyResult;

internal sealed class UnifyResultFilter : IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        var http = context.HttpContext;
        if (ResultContract.GetMarker(http) is not { } marker ||
            !ResultContract.CanWrite(http) || !ResultContract.IsJson(http.Response.ContentType))
        {
            return;
        }

        var (value, explicitStatus) = context.Result switch
        {
            ObjectResult obj when obj.Formatters.Count == 0 &&
                (obj.ContentTypes.Count == 0 || obj.ContentTypes.Any(ResultContract.IsJson))
                => (obj.Value, obj.StatusCode),
            JsonResult json when ResultContract.IsJson(json.ContentType) => (json.Value, json.StatusCode),
            _ => default
        };

        var status = explicitStatus ?? (value as ProblemDetails)?.Status ?? http.Response.StatusCode;
        var plainText = status < 400 && value is string &&
            context.Result is ObjectResult { ContentTypes.Count: 0 } && http.Response.ContentType is null;
        if (value is null || plainText || !ResultContract.IsSupportedStatus(status) ||
            !http.RequestServices.GetRequiredKeyedService<ResultContract>(marker.ProviderName).CanWrap(value.GetType()))
        {
            return;
        }

        if (status >= 400 && !ResultContract.AcceptsJson(http.Request))
        {
            context.Result = new StatusCodeResult(status);
            return;
        }

        var body = ResultContract.Create(http, marker, status, value);
        if (context.Result is JsonResult source)
        {
            context.Result = new JsonResult(body, source.SerializerSettings)
            {
                StatusCode = status,
                ContentType = value is ProblemDetails ? "application/json" : source.ContentType
            };
            return;
        }

        if (value is ProblemDetails)
        {
            context.Result = new ObjectResult(body) { StatusCode = status, ContentTypes = { "application/json" } };
            return;
        }

        var original = (ObjectResult)context.Result;
        var result = new WrappedObjectResult(original, body) { StatusCode = status };
        foreach (var contentType in original.ContentTypes.Where(ResultContract.IsJson))
        {
            result.ContentTypes.Add(contentType);
        }
        context.Result = result;
    }

    public void OnResultExecuted(ResultExecutedContext context) { }

    // 原结果可能被复用。只把请求数据放入新对象，仍由 MVC 的 CreatedAtAction 等生成 Location。
    private sealed class WrappedObjectResult(ObjectResult source, object body) : ObjectResult(body)
    {
        public override void OnFormatting(ActionContext context) => source.OnFormatting(context);
    }
}
