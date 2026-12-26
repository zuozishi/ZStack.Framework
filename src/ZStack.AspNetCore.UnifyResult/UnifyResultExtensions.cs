using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ZStack.AspNetCore.UnifyResult;

/// <summary>为宿主注册统一响应，并在指定端点上启用。</summary>
public static class UnifyResultExtensions
{
    /// <summary>注册默认提供器、MVC 过滤器、错误写入器与 API 描述。异常处理管道由应用显式启用。</summary>
    public static IServiceCollection AddZStackUnifyResult(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(ResultContract) && d.ServiceKey is null))
        {
            return services;
        }

        services.AddSingleton(new ResultContract(typeof(RESTfulResultProvider), typeof(RESTfulResult<>)));
        services.TryAddScoped<IUnifyResultProvider, RESTfulResultProvider>();
        services.AddSingleton(typeof(MinimalResultAdapter<>));
        services.Configure<MvcOptions>(options => options.Filters.Add<UnifyResultFilter>(int.MaxValue));
        services.TryAddEnumerable(ServiceDescriptor.Transient<IApiDescriptionProvider, UnifyResponseDescriptions>());
        // ProblemDetailsService 按注册顺序选择第一个可用写入器，兼容先调用 AddControllers 的宿主。
        services.Insert(0, ServiceDescriptor.Singleton<IProblemDetailsWriter, UnifyProblemDetailsWriter>());
        return services;
    }

    /// <summary>注册请求作用域内的具名提供器。同名同配置可重复注册，冲突时抛出异常。</summary>
    /// <typeparam name="TProvider">构造响应对象的提供器。</typeparam>
    /// <param name="services">当前宿主的服务集合。</param>
    /// <param name="name">端点选择的提供器名称，区分大小写。</param>
    /// <param name="responseType">提供器的响应模型类型。可以是普通类型或带一个类型参数的泛型定义。</param>
    public static IServiceCollection AddZStackUnifyResultProvider<TProvider>(
        this IServiceCollection services, string name, Type responseType)
        where TProvider : class, IUnifyResultProvider
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(responseType);
        if (responseType == typeof(void) || responseType == typeof(object) ||
            responseType.ContainsGenericParameters &&
            (!responseType.IsGenericTypeDefinition || responseType.GetGenericArguments().Length != 1))
        {
            throw new ArgumentException("请指定具体的响应模型或仅有一个类型参数的泛型定义。", nameof(responseType));
        }

        services.AddZStackUnifyResult();
        var contract = new ResultContract(typeof(TProvider), responseType);
        var existing = services.FirstOrDefault(d => d.ServiceType == typeof(ResultContract) && name.Equals(d.ServiceKey));
        if (existing is not null)
        {
            if (contract != existing.KeyedImplementationInstance as ResultContract)
            {
                throw new InvalidOperationException($"统一响应提供器 '{name}' 的注册冲突。");
            }
            return services;
        }

        services.AddKeyedSingleton(name, contract);
        services.AddKeyedScoped<IUnifyResultProvider, TProvider>(name);
        return services;
    }

    /// <summary>将附加信息保存在当前请求内，供统一成功响应使用。多次调用时使用最后一次的值。</summary>
    public static void SetUnifyResultExtras(this HttpContext context, object? extras)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Features.Set(new ResultExtras(extras));
    }

    /// <summary>对该 Minimal API 启用统一响应，可指定已注册的提供器名称。</summary>
    public static RouteHandlerBuilder WithZStackUnifyResult(
        this RouteHandlerBuilder builder, string? providerName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var marker = providerName is null ? new UnifyResultAttribute() : new UnifyResultAttribute(providerName);
        builder.Add(endpoint =>
        {
            if (endpoint.FilterFactories.Contains(MinimalResultFilter.Create))
            {
                if (endpoint.Metadata.OfType<UnifyResultAttribute>().Last().ProviderName != providerName)
                {
                    throw new InvalidOperationException("同一个端点不能选择不同的统一响应提供器。");
                }
                return;
            }

            endpoint.Metadata.Add(marker);
            endpoint.FilterFactories.Add(MinimalResultFilter.Create);
        });
        return builder;
    }

    /// <summary>
    /// 为已启用统一响应且没有正文的 401、403 写入 JSON，保留认证挑战头。
    /// 请在路由之后、认证和授权之前调用。
    /// </summary>
    public static IApplicationBuilder UseZStackUnifyResultStatusCodes(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseStatusCodePages(async page =>
        {
            var http = page.HttpContext;
            if (http.Response.StatusCode is 401 or 403 && ResultContract.GetMarker(http) is { } marker)
            {
                await ResultContract.WriteErrorAsync(http, marker, http.Response.StatusCode);
            }
        });
    }
}

internal sealed record ResultExtras(object? Value);
