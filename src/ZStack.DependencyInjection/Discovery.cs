using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace ZStack.DependencyInjection;

/// <summary>指定一个注册契约，省略契约时注册实现本身。</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class InjectionAttribute(ServiceLifetime lifetime, Type? serviceType = null) : Attribute
{
    /// <summary>服务生命周期。</summary>
    public ServiceLifetime Lifetime { get; } = lifetime;
    /// <summary>显式服务类型。</summary>
    public Type? ServiceType { get; } = serviceType;
}

/// <summary>仅检查调用方指定的已加载程序集。</summary>
public static class ServiceDiscovery
{
    /// <summary>返回标注服务的确定性快照。遇到无效声明或重复契约时拒绝整批。</summary>
    public static IReadOnlyList<ServiceDescriptor> Discover(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        if (assemblies.Length == 0 || assemblies.Any(a => a is null || a.IsDynamic))
            throw new ArgumentException("请显式指定静态程序集。", nameof(assemblies));

        var result = new List<ServiceDescriptor>();
        var contracts = new HashSet<Type>();
        foreach (var type in assemblies.Distinct().OrderBy(a => a.FullName, StringComparer.Ordinal)
                     .SelectMany(a => a.GetTypes().OrderBy(t => t.FullName, StringComparer.Ordinal)))
        {
            if (type.GetCustomAttribute<InjectionAttribute>() is not { } marker)
                continue;

            var contract = marker.ServiceType ?? type;
            if (type.IsAbstract || type.ContainsGenericParameters || type.GetConstructors().Length == 0 ||
                !contract.IsAssignableFrom(type) || !Enum.IsDefined(marker.Lifetime) || !contracts.Add(contract))
                throw new InvalidOperationException($"无效或重复的服务声明 {type.FullName} → {contract.FullName}。");

            result.Add(ServiceDescriptor.Describe(contract, type, marker.Lifetime));
        }
        return result;
    }

    /// <summary>批量注册。等价声明幂等，冲突时保留原集合并报错。</summary>
    public static IServiceCollection AddZStackServices(this IServiceCollection services, params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(services);
        var pending = new List<ServiceDescriptor>();
        foreach (var item in Discover(assemblies))
        {
            var existing = services.Where(s => !s.IsKeyedService && s.ServiceType == item.ServiceType).ToArray();
            if (existing.Length == 0)
                pending.Add(item);
            else if (existing.Length != 1 || existing[0].ImplementationType != item.ImplementationType ||
                     existing[0].Lifetime != item.Lifetime)
                throw new InvalidOperationException($"服务契约冲突 {item.ServiceType.FullName}。");
        }
        foreach (var item in pending)
            services.Add(item);
        return services;
    }

    /// <summary>在独立作用域内同步执行并释放服务。</summary>
    public static void UseZStackScope(this IServiceScopeFactory factory, Action<IServiceProvider> action)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        using var scope = factory.CreateScope();
        action(scope.ServiceProvider);
    }

    /// <summary>等待工作完成后异步释放作用域，透传异常及取消。</summary>
    public static async Task UseZStackScopeAsync(this IServiceScopeFactory factory,
        Func<IServiceProvider, CancellationToken, Task> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();
        await using var scope = factory.CreateAsyncScope();
        await action(scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
    }
}
