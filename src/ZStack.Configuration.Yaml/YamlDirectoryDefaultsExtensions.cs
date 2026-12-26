using Microsoft.Extensions.Hosting;

namespace ZStack.Configuration.Yaml;

/// <summary>为当前宿主的目录默认值启用 YAML。</summary>
public static class YamlDirectoryDefaultsExtensions
{
    /// <summary>
    /// 从 defaults 和 environments/{环境名} 一次性读取 JSON、INI、YAML 和 YML。
    /// 同层完整键不可重复，当前环境优先，保留宿主已声明的值和显式 null。
    /// </summary>
    /// <param name="builder">通用宿主或 Web 应用的构建器。</param>
    /// <param name="directory">相对于内容根目录的配置目录。</param>
    public static void AddZStackDirectoryDefaultsWithYaml(
        this IHostApplicationBuilder builder, string directory = "Configuration") =>
        DirectoryDefaultsExtensions.AddDirectoryDefaults(builder, directory, YamlConfigurationFile.Read);
}
