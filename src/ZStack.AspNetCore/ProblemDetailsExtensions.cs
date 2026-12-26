using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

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
        if (services.Any(d => d.ServiceType == typeof(IExceptionHandler) &&
                              d.ImplementationType == typeof(UnexpectedExceptionHandler)))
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
}
