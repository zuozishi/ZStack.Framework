using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ZStack.AspNetCore;

/// <summary>注册 Web API 的错误响应策略。</summary>
public static class ProblemDetailsExtensions
{
    /// <summary>
    /// 为未处理异常及 ApiController 模型验证失败注册 Problem Details。
    /// 需在应用管道中显式调用 UseExceptionHandler。已有业务异常处理器请先注册。
    /// </summary>
    public static IServiceCollection AddZStackProblemDetails(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(IsFallback))
        {
            return services;
        }

        services.AddProblemDetails();
        services.AddExceptionHandler<UnexpectedExceptionHandler>();
        services.PostConfigure<ApiBehaviorOptions>(options =>
        {
            options.InvalidModelStateResponseFactory = context =>
            {
                var problem = ApiProblems.ValidationFailed(context.HttpContext);
                return new ObjectResult(problem)
                {
                    StatusCode = problem.Status,
                    ContentTypes = { "application/problem+json" }
                };
            };
        });
        return services;
    }

    /// <summary>
    /// 注册单例异常处理器并确保通用 500 处理器最后执行。相同处理器只注册一次。
    /// 同时注册 <see cref="AddZStackProblemDetails"/>，请求级依赖请从当前请求作用域解析。
    /// </summary>
    public static IServiceCollection AddZStackExceptionHandler<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IServiceCollection services) where THandler : class, IExceptionHandler
    {
        services.AddZStackProblemDetails();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionHandler, THandler>());

        // 保留宿主提供的处理器顺序，包括先注册 Problem Details 时追加的处理器。
        var fallback = services.First(IsFallback);
        services.Remove(fallback);
        services.Add(fallback);
        return services;
    }

    private static bool IsFallback(ServiceDescriptor descriptor) =>
        !descriptor.IsKeyedService && descriptor.ServiceType == typeof(IExceptionHandler) &&
        descriptor.ImplementationType == typeof(UnexpectedExceptionHandler);
}
