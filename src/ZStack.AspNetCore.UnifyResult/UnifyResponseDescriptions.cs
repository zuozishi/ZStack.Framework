using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.AspNetCore.UnifyResult;

internal sealed class UnifyResponseDescriptions(IServiceProvider services) : IApiDescriptionProvider
{
    public int Order => int.MinValue;

    public void OnProvidersExecuting(ApiDescriptionProviderContext context) { }

    public void OnProvidersExecuted(ApiDescriptionProviderContext context)
    {
        var models = services.GetService<IModelMetadataProvider>();
        foreach (var api in context.Results)
        {
            var metadata = api.ActionDescriptor.EndpointMetadata;
            if (metadata.OfType<NonUnifyAttribute>().Any() ||
                metadata.OfType<UnifyResultAttribute>().LastOrDefault() is not { } marker)
            {
                continue;
            }

            var contract = services.GetRequiredKeyedService<ResultContract>(marker.ProviderName);
            foreach (var response in api.SupportedResponseTypes)
            {
                if (response.Type is not { } type || !ResultContract.IsSupportedStatus(response.StatusCode) ||
                    !contract.CanWrap(type) ||
                    type == typeof(string) && response.StatusCode < 400 &&
                    response.ApiResponseFormats.Any(f => f.MediaType == "text/plain") ||
                    response.ApiResponseFormats.Count != 0 &&
                    !response.ApiResponseFormats.Any(f => ResultContract.IsJson(f.MediaType)))
                {
                    continue;
                }

                // 错误时 result 为空，不能把 ProblemDetails 或其他原始错误对象写成嵌套的数据模型。
                var valueType = response.StatusCode >= 400 ? typeof(object) : type;
                var model = contract.ModelType.IsGenericTypeDefinition
                    ? contract.ModelType.MakeGenericType(valueType)
                    : contract.ModelType;
                response.Type = model;
                response.ModelMetadata = models?.GetMetadataForType(model);
                response.ApiResponseFormats.Clear();
                response.ApiResponseFormats.Add(new ApiResponseFormat { MediaType = "application/json" });
            }
        }
    }
}
