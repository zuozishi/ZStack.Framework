using Microsoft.Extensions.DependencyInjection;
using ZStack.Serialization.Json;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;
using MvcJsonOptions = Microsoft.AspNetCore.Mvc.JsonOptions;

namespace ZStack.AspNetCore.Json;

/// <summary>为当前 ASP.NET Core 宿主注册 JSON 时间约定。</summary>
public static class JsonExtensions
{
    /// <summary>在注册时校验并固定配置，同时应用到 Minimal API 与 MVC 的默认 JSON 选项。</summary>
    /// <remarks>不会注册控制器或覆盖应用已有的转换器。同一宿主仅注册一次。</remarks>
    public static IServiceCollection AddZStackJson(this IServiceCollection services, Action<ZStackJsonOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        if (services.Any(d => !d.IsKeyedService && d.ServiceType == typeof(Registration)))
        {
            throw new InvalidOperationException("同一宿主只能注册一次 AddZStackJson，请合并时间设置。");
        }

        var settings = new ZStackJsonOptions();
        configure(settings);
        var apply = settings.CreateConfigurator();

        // 两条管道拥有各自的默认值与用户选项。等常规配置完成后再追加时间转换器。
        services.AddSingleton(new Registration());
        services.PostConfigure<HttpJsonOptions>(options => apply(options.SerializerOptions));
        services.PostConfigure<MvcJsonOptions>(options => apply(options.JsonSerializerOptions));
        return services;
    }

    private sealed class Registration;
}
