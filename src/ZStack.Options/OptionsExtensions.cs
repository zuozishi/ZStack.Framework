using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ZStack.Options;

/// <summary>显式绑定当前宿主中的默认选项或命名选项。</summary>
public static class OptionsExtensions
{
    /// <summary>
    /// 绑定当前容器的配置，拒绝未知字段，启用数据注解和宿主启动校验。
    /// 同一类型、名称和配置节只注册一次。
    /// </summary>
    /// <typeparam name="TOptions">具有公共无参构造函数的选项类型。</typeparam>
    /// <param name="services">当前宿主的服务集合。</param>
    /// <param name="sectionName">显式配置节路径。省略时取 <see cref="OptionsSectionAttribute"/>，其次取去掉 Options 后缀的类型名。</param>
    /// <param name="name">区分大小写的选项名。null 或空字符串表示默认选项。</param>
    public static IServiceCollection AddZStackOptions<TOptions>(
        this IServiceCollection services, string? sectionName = null, string? name = null)
        where TOptions : class, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        sectionName ??= DefaultSection(typeof(TOptions));
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);
        if (sectionName.Split(':').Any(part => part.Length == 0 || part != part.Trim() || part.Any(char.IsControl)))
        {
            throw new ArgumentException("配置节路径不能包含空段、段首尾空白或控制字符。", nameof(sectionName));
        }

        name ??= Microsoft.Extensions.Options.Options.DefaultName;
        if (name != name.Trim() || name.Any(char.IsControl))
        {
            throw new ArgumentException("选项名不能包含首尾空白或控制字符。", nameof(name));
        }

        foreach (var descriptor in services)
        {
            if (!descriptor.IsKeyedService && descriptor.ImplementationInstance is SectionSetup<TOptions> setup &&
                setup.Name == name)
            {
                if (setup.Path.Equals(sectionName, StringComparison.OrdinalIgnoreCase))
                {
                    return services;
                }
                throw new InvalidOperationException($"同一类型的同名选项只能绑定一个配置节。请检查 {typeof(TOptions).Name} 的注册。");
            }
        }

        var registration = new SectionSetup<TOptions>(name, sectionName);
        services.AddOptions<TOptions>(name).Configure<IConfiguration>(registration.Bind).ValidateOnStart();
        services.AddSingleton<IValidateOptions<TOptions>>(registration);
        services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(sp =>
            new ConfigurationChangeTokenSource<TOptions>(name, sp.GetRequiredService<IConfiguration>()));
        return services;
    }

    private static string DefaultSection(Type type)
    {
        if (type.GetCustomAttribute<OptionsSectionAttribute>() is { } section)
        {
            return section.Key;
        }
        const string suffix = "Options";
        return type.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? type.Name[..^suffix.Length] : type.Name;
    }
}
