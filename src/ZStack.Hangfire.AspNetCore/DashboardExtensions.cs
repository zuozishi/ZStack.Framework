using Hangfire;
using Hangfire.Dashboard;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ZStack.Hangfire.AspNetCore;

/// <summary>在应用指定的授权策略下开放当前宿主的 Hangfire Dashboard。</summary>
public static class DashboardExtensions
{
    /// <summary>显式映射管理界面。默认只读，始终要求身份验证并保留防伪令牌检查。</summary>
    public static IEndpointConventionBuilder MapZStackHangfireDashboard(this IEndpointRouteBuilder endpoints,
        string authorizationPolicy, string path = "/hangfire", bool readOnly = true)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(authorizationPolicy);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!path.StartsWith('/') || path.Split('/').Skip(1).Any(segment =>
            segment.Length == 0 || segment.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')))
        {
            throw new ArgumentException("Dashboard 需要独立的绝对路径，例如 /ops/jobs。", nameof(path));
        }

        var services = endpoints.ServiceProvider;
        var registrations = services.GetRequiredService<IServiceProviderIsService>();
        if (!registrations.IsService(typeof(IAuthorizationService)) || !registrations.IsService(typeof(IAntiforgery)))
        {
            throw new InvalidOperationException("Dashboard 需要应用先注册 AddAuthorization 和 AddAntiforgery。");
        }
        var options = services.GetRequiredService<IOptionsFactory<DashboardOptions>>().Create(nameof(HangfireOptions));
        options.Authorization = [new AuthenticatedUserFilter()];
        options.IsReadOnlyFunc = _ => readOnly;
        options.DisplayStorageConnectionString = false;
        options.IgnoreAntiforgeryToken = false;
        var storage = services.GetRequiredService<IBackgroundJobClientV2>().Storage;

        var branch = endpoints.CreateApplicationBuilder();
        branch.UsePathBase(path);
        var dashboard = new AspNetCoreDashboardMiddleware(
            _ => Task.CompletedTask, storage, options, DashboardRoutes.Routes, finalizeWhenNotFound: true);
        branch.Run(dashboard.Invoke);
        return endpoints.Map(path + "/{**dashboardPath}", branch.Build()).RequireAuthorization(authorizationPolicy);
    }

    private sealed class AuthenticatedUserFilter : IDashboardAuthorizationFilter
    {
        public bool Authorize(DashboardContext context)
        {
            var http = context.GetHttpContext();
            return http.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is null &&
                http.User.Identities.Any(identity => identity.IsAuthenticated);
        }
    }
}
