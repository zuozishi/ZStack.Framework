using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SqlSugar;

namespace ZStack.SqlSugar;

/// <summary>显式注册 SqlSugar 数据访问服务。</summary>
public static class SqlSugarExtensions
{
    /// <summary>绑定 DbConnection 配置节。注册和宿主启动不会连接或修改数据库。</summary>
    public static IServiceCollection AddZStackSqlSugar(
        this IServiceCollection services, IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);

        var previous = services.FirstOrDefault(d => d.ServiceType == typeof(Registration));
        if (previous?.ImplementationInstance is Registration registration)
        {
            var original = registration.Section;
            if (ReferenceEquals(section, original) ||
                (section.Path.Equals(original.Path, StringComparison.OrdinalIgnoreCase) &&
                 ReferenceEquals(section.GetReloadToken(), original.GetReloadToken())))
            {
                return services;
            }

            throw new InvalidOperationException("同一宿主只能绑定一个 SqlSugar 配置节。");
        }

        services.AddSingleton(new Registration(section));
        services.AddOptions<DbConnectionOptions>()
            .Configure(options => ConnectionOptionsSetup.Bind(section, options))
            .PostConfigure(ConnectionOptionsSetup.Defaults)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DbConnectionOptions>>(new ConnectionOptionsSetup(section.Path));

        // 复用启动校验读取的快照，避免随后解析 IOptions 时重新读取已变化的配置。
        services.TryAddSingleton<IOptions<DbConnectionOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptionsMonitor<DbConnectionOptions>>().CurrentValue));
        services.AddSingleton<DatabaseCatalog>();
        services.AddKeyedSingleton<DataSource>(KeyedService.AnyKey, (sp, key) =>
            new DataSource(sp.GetRequiredService<DatabaseCatalog>().Get((string)key!),
                sp.GetService<ILoggerFactory>()));
        services.TryAddScoped<ISqlSugarClient>(sp =>
            sp.GetRequiredKeyedService<DataSource>(DbConnectionOptions.Main).CreateClient(sp));
        services.AddKeyedScoped<NamedClient>(KeyedService.AnyKey, (sp, key) =>
            new NamedClient(sp.GetRequiredKeyedService<DataSource>(key).CreateClient(sp)));
        services.TryAddScoped<ISqlSugarService>(sp => new SqlSugarService(
            sp.GetRequiredService<DatabaseCatalog>(),
            id => id == DbConnectionOptions.Main
                ? sp.GetRequiredService<ISqlSugarClient>()
                : sp.GetRequiredKeyedService<NamedClient>(id).Client));
        services.TryAddScoped(typeof(DbRepository<>));
        return services;
    }

    private sealed record Registration(IConfigurationSection Section);

    // 使用内部服务类型，避免占用应用自己的 ISqlSugarClient 键。每个客户端只由容器释放一次。
    private sealed class NamedClient(ISqlSugarClient client) : IDisposable
    {
        public ISqlSugarClient Client { get; } = client;
        public void Dispose() => Client.Dispose();
    }
}
