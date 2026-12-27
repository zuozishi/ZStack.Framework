using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ZStack.AspNetCore.OpenApi;

internal sealed class OpenApiEndpoints(OpenApiSettings settings)
{
    internal const string DocumentEndpoint = "ZStack.AspNetCore.OpenApi.Document";

    private readonly HashSet<string> _mapped = new(StringComparer.Ordinal);
    internal OpenApiSettings Settings => settings;
    internal bool DocumentMapped => _mapped.Contains(nameof(OpenApiExtensions.MapZStackOpenApi));

    internal static OpenApiEndpoints For(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.ServiceProvider.GetService<OpenApiEndpoints>() ??
            throw new InvalidOperationException("映射 API 文档前请先调用 AddZStackOpenApi。");
    }

    internal IEndpointConventionBuilder Map(IEndpointRouteBuilder endpoints, string mapping,
        Func<IEndpointConventionBuilder> create)
    {
        var services = endpoints.ServiceProvider;
        var environment = services.GetRequiredService<IHostEnvironment>();
        if (!settings.Enable ||
            !(settings.Environments?.Any(environment.IsEnvironment) ?? environment.IsDevelopment()))
        {
            return endpoints.MapGroup("");
        }

        if (_mapped.Contains(mapping))
        {
            throw new InvalidOperationException($"同一宿主只能调用一次 {mapping}。");
        }
        if (settings.AuthorizationPolicy is { } name)
        {
            var registrations = services.GetRequiredService<IServiceProviderIsService>();
            if (!registrations.IsService(typeof(IAuthenticationService)) ||
                !registrations.IsService(typeof(IAuthorizationService)))
            {
                throw new InvalidOperationException("OpenApi:AuthorizationPolicy 需要宿主注册认证和授权服务。");
            }
            // 自定义提供程序可在收到请求时动态生成策略。
            if (services.GetRequiredService<IAuthorizationPolicyProvider>().GetType() == typeof(DefaultAuthorizationPolicyProvider)
                && services.GetRequiredService<IOptions<AuthorizationOptions>>().Value.GetPolicy(name) is null)
            {
                throw new InvalidOperationException("请先注册 OpenApi:AuthorizationPolicy 指定的策略。");
            }
        }

        var builder = create();
        _mapped.Add(mapping);

        if (settings.AuthorizationPolicy is not null)
        {
            builder.RequireAuthorization(settings.AuthorizationPolicy);
        }
        // 文档和资源都必须遵循宿主的具名策略和回退策略。
        builder.Finally(endpoint =>
        {
            for (var i = endpoint.Metadata.Count - 1; i >= 0; i--)
            {
                if (endpoint.Metadata[i] is IAllowAnonymous)
                {
                    endpoint.Metadata.RemoveAt(i);
                }
            }
        });
        return builder.AddEndpointFilter((context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            return http.Request.RouteValues["documentName"] is string documentName && !settings.Groups.ContainsKey(documentName)
                ? ValueTask.FromResult<object?>(Results.NotFound())
                : next(context);
        });
    }
}
