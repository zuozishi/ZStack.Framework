using Microsoft.Extensions.DependencyInjection;

namespace ZStack.AspNetCore.Exceptions;

/// <summary>注册应用异常与 ASP.NET Core 的适配器。</summary>
public static class ExceptionServiceCollectionExtensions
{
    /// <summary>
    /// 将 4xx 应用异常映射为 Problem Details，同时启用 <see cref="ProblemDetailsExtensions.AddZStackProblemDetails"/>。
    /// 先注册宿主自定义处理器。管道中仍需显式调用 <c>UseExceptionHandler()</c>。
    /// </summary>
    public static IServiceCollection AddZStackExceptions(this IServiceCollection services) =>
        services.AddZStackExceptionHandler<AppExceptionHandler>();
}
