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

    private bool _documentMapped;
    private bool _scalarMapped;

    internal static IEndpointConventionBuilder Map(IEndpointRouteBuilder endpoints, bool scalar,
        Func<OpenApiSettings, IEndpointConventionBuilder> create)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var registration = endpoints.ServiceProvider.GetService<OpenApiEndpoints>() ??
            throw new InvalidOperationException("映射 API 文档前请先调用 AddZStackOpenApi。");
        return registration.MapCore(endpoints, scalar, create);
    }

    private IEndpointConventionBuilder MapCore(IEndpointRouteBuilder endpoints, bool scalar,
        Func<OpenApiSettings, IEndpointConventionBuilder> create)
    {
        var services = endpoints.ServiceProvider;
        var environment = services.GetRequiredService<IHostEnvironment>();
        if (!settings.Enable || (scalar && !settings.EnableScalar) ||
            !(settings.Environments?.Any(environment.IsEnvironment) ?? environment.IsDevelopment()))
        {
            return endpoints.MapGroup("");
        }

        if (scalar ? _scalarMapped : _documentMapped)
        {
            throw new InvalidOperationException(scalar
                ? "同一宿主只能调用一次 MapZStackScalar。"
                : "同一宿主只能调用一次 MapZStackOpenApi。");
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

        var builder = create(settings);
        if (scalar)
        {
            _scalarMapped = true;
        }
        else
        {
            _documentMapped = true;
        }

        if (settings.AuthorizationPolicy is not null)
        {
            builder.RequireAuthorization(settings.AuthorizationPolicy);
        }
        // Scalar 对内置资源设置了允许匿名。统一移除，确保宿主的具名策略和回退策略同样适用于资源。
        builder.Finally(endpoint =>
        {
            if (scalar && !_documentMapped)
            {
                throw new InvalidOperationException("Scalar 需要通过 MapZStackOpenApi 映射文档。");
            }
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
