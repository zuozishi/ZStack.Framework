using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Scalar.AspNetCore;
using ZStack.AspNetCore.OpenApi;

namespace ZStack.AspNetCore.Scalar;

/// <summary>使用当前宿主的 OpenAPI 分组配置映射同源 Scalar 界面。</summary>
public static class ScalarExtensions
{
    /// <summary>在允许的环境中映射 Scalar 界面、跳转和资源。文档 JSON 由 MapZStackOpenApi 单独映射。</summary>
    public static IEndpointConventionBuilder MapZStackScalar(this IEndpointRouteBuilder endpoints)
    {
        var registration = OpenApiEndpoints.For(endpoints);
        if (!registration.Settings.EnableScalar)
        {
            return endpoints.MapGroup("");
        }

        return registration.Map(endpoints, nameof(MapZStackScalar), () =>
        {
            var builder = MapReference(endpoints, registration.Settings);
            // 允许先映射界面，构建端点时再核实同一宿主已映射文档。
            builder.Finally(_ =>
            {
                if (!registration.DocumentMapped)
                {
                    throw new InvalidOperationException("Scalar 需要通过 MapZStackOpenApi 映射文档。");
                }
            });
            return builder;
        });
    }

    private static IEndpointConventionBuilder MapReference(IEndpointRouteBuilder endpoints, OpenApiSettings settings)
    {
        if (settings.Groups.ContainsKey("scalar.js") || settings.Groups.ContainsKey("scalar.aspnetcore.js") ||
            settings.Groups.ContainsKey("favicon.svg"))
        {
            throw new InvalidOperationException("OpenApi:Groups 的分组名不能与 Scalar 的脚本或图标文件名相同。");
        }

        var links = endpoints.ServiceProvider.GetRequiredService<LinkGenerator>();
        return endpoints.MapScalarApiReference(settings.ScalarPath, (options, context) =>
        {
            options.DisableAgent()
                .DisableTelemetry()
                .HideOpenInAiLinks()
                .HideDeveloperTools()
                .HideClientButton()
                .WithNonce();
            options.PersistentAuthentication = false;
            foreach (var (name, title) in settings.Groups)
            {
                // 由路由生成包含 MapGroup 前缀的本地路径。Scalar 的脚本会在浏览器中补上 PathBase。
                var path = links.GetPathByName(OpenApiEndpoints.DocumentEndpoint, new { documentName = name }) ??
                    throw new InvalidOperationException("Scalar 需要通过 MapZStackOpenApi 映射文档。");
                options.AddDocument(name, title, path, isDefault:
                    name.Equals(OpenApiSettings.DefaultGroup, StringComparison.OrdinalIgnoreCase));
                if (name.Equals(context.Request.RouteValues["documentName"] as string, StringComparison.OrdinalIgnoreCase))
                {
                    options.WithOpenApiRoutePattern(path);
                }
            }

            context.Response.OnStarting(() =>
            {
                var nonce = context.Items[ScalarOptions.NonceHttpContextItemKey];
                context.Response.Headers.Append("Content-Security-Policy",
                    $"default-src 'self'; script-src 'self' 'nonce-{nonce}'; style-src 'self' 'unsafe-inline'; " +
                    "img-src 'self' blob: data:; worker-src 'self' blob:; connect-src 'self'; " +
                    "object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'self'");
                context.Response.Headers.Append("Referrer-Policy", "no-referrer");
                return Task.CompletedTask;
            });
        });
    }
}
