using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.AspNetCore.OpenApi;

/// <summary>为当前宿主注册分组文档并按环境映射 JSON 端点。</summary>
public static class OpenApiExtensions
{
    /// <summary>按可选的 OpenApi 节注册文档。省略分组时，未分组的 API 归入 default。</summary>
    public static IServiceCollection AddZStackOpenApi(this IServiceCollection services, IConfigurationSection? section = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(OpenApiEndpoints)))
        {
            throw new InvalidOperationException("同一宿主只能注册一次 AddZStackOpenApi，请将分组配置在同一个 OpenApi 节内。");
        }

        var settings = OpenApiSettings.Read(section);
        services.AddSingleton(_ => new OpenApiEndpoints(settings));
        if (settings.Enable)
        {
            foreach (var (name, title) in settings.Groups)
            {
                services.AddOpenApi(name, options =>
                {
                    // .NET 10 为泛型实参中的数组生成带 [] 的名称，不能作为 OpenAPI 组件键。
                    var createId = options.CreateSchemaReferenceId;
                    options.CreateSchemaReferenceId = info => createId(info)?.Replace("[]", "-Array", StringComparison.Ordinal);
                    options.ShouldInclude = api =>
                        name.Equals(api.GroupName ?? OpenApiSettings.DefaultGroup, StringComparison.OrdinalIgnoreCase);
                    options.AddDocumentTransformer((document, _, _) =>
                    {
                        document.Info.Title = title;
                        return Task.CompletedTask;
                    });
                });
            }
        }
        return services;
    }

    /// <summary>在允许的环境中映射分组 JSON 文档。默认仅在 Development 映射 /openapi/{documentName}.json。</summary>
    public static IEndpointConventionBuilder MapZStackOpenApi(this IEndpointRouteBuilder endpoints)
    {
        var registration = OpenApiEndpoints.For(endpoints);
        return registration.Map(endpoints, nameof(MapZStackOpenApi), () =>
            endpoints.MapOpenApi(registration.Settings.DocumentPattern).WithName(OpenApiEndpoints.DocumentEndpoint));
    }
}
