using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace ZStack.Configuration;

/// <summary>为当前宿主补充来自目录的配置默认值。</summary>
public static class DirectoryDefaultsExtensions
{
    /// <summary>
    /// 读取 defaults 和 environments/{环境名} 下的 JSON、INI 文件。
    /// 只补齐调用时缺少的键，保留显式 null。文件变更在下次启动时生效。
    /// </summary>
    /// <param name="builder">当前通用宿主或 Web 应用的构建器。</param>
    /// <param name="directory">相对于内容根目录的配置目录。</param>
    public static void AddZStackDirectoryDefaults(
        this IHostApplicationBuilder builder, string directory = "Configuration") =>
        AddDirectoryDefaults(builder, directory, null);

    internal static void AddDirectoryDefaults(
        IHostApplicationBuilder builder, string directory, DirectoryFileReader? readAdditional)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(directory, builder.Environment.ContentRootPath));
        var environment = builder.Environment.EnvironmentName;
        var key = typeof(Registration);
        if (builder.Properties.TryGetValue(key, out var registered) && registered is Registration previous)
        {
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (previous.Root.Equals(root, comparison) && previous.Environment == environment &&
                previous.ReadAdditional == readAdditional)
            {
                return;
            }

            throw new InvalidOperationException("同一宿主只能选择一组配置目录、环境和文件格式。");
        }

        if (builder.Configuration is not IConfigurationRoot configuration)
        {
            throw new NotSupportedException("目录默认值需要能够枚举配置提供器的 IConfigurationRoot。");
        }

        // 先完成解析和冲突检查，再追加一次。插入或替换既有源可能重建提供器并丢失运行时赋值。
        var values = new DirectoryDefaultsLoader(readAdditional).Load(root, environment);
        var providers = configuration.Providers.ToArray();
        var missing = values.Where(pair => !providers.Any(p => p.TryGet(pair.Key, out _))).ToArray();
        builder.Configuration.AddInMemoryCollection(missing);
        builder.Properties[key] = new Registration(root, environment, readAdditional);
    }

    private sealed record Registration(string Root, string Environment, DirectoryFileReader? ReadAdditional);
}
