using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace ZStack.Configuration;

// 可选格式只解析单个文件。返回 null 表示不识别该格式，合并和冲突检查仍由目录加载器负责。
internal delegate IReadOnlyDictionary<string, string?>? DirectoryFileReader(string file);

internal sealed class DirectoryDefaultsLoader(DirectoryFileReader? readAdditional)
{
    public Dictionary<string, string?> Load(string root, string environment)
    {
        if (string.IsNullOrWhiteSpace(environment) || environment is "." or ".." ||
            environment.IndexOfAny(['/', '\\', ':']) >= 0 ||
            environment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            environment.EndsWith('.') || environment.EndsWith(' '))
        {
            throw new ArgumentException("环境名必须是单个有效的目录名。", nameof(environment));
        }

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        LoadLayer(Path.Combine(root, "defaults"), values);
        var overrides = Path.Combine(root, "environments", environment);
        if (Directory.Exists(overrides))
        {
            LoadLayer(overrides, values);
        }

        return values;
    }

    private void LoadLayer(string directory, Dictionary<string, string?> values)
    {
        var origins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
        {
            if (file.EndsWith(".schema.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var (key, value) in Read(file))
            {
                if (!origins.TryAdd(key, file))
                {
                    throw new InvalidDataException(
                        $"配置键“{key}”在同层文件“{origins[key]}”与“{file}”中重复。");
                }

                values[key] = value;
            }
        }
    }

    private IEnumerable<KeyValuePair<string, string?>> Read(string file)
    {
        var extension = Path.GetExtension(file).ToLowerInvariant();
        return extension is ".json" or ".ini"
            ? ReadBuiltIn(file, extension)
            : readAdditional?.Invoke(file) ??
                throw new NotSupportedException($"不支持配置文件“{file}”。请检查已启用的格式，或由应用单独加载。");
    }

    private static IEnumerable<KeyValuePair<string, string?>> ReadBuiltIn(string file, string extension)
    {
        using var stream = File.OpenRead(file);
        var builder = new ConfigurationBuilder();
        if (extension == ".json")
        {
            builder.AddJsonStream(stream);
        }
        else
        {
            builder.AddIniStream(stream);
        }

        IConfigurationRoot config;
        try
        {
            config = builder.Build();
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidDataException)
        {
            // INI 解析异常可能携带原始行，不能将其作为内部异常写入诊断。
            throw new InvalidDataException($"无法解析配置文件“{file}”，请检查格式和重复键。");
        }

        using var lifetime = config as IDisposable;
        var provider = config.Providers.Single();
        foreach (var (key, _) in config.AsEnumerable())
        {
            // AsEnumerable 还会产生父节点。只导入提供器真正声明过的键。
            if (provider.TryGet(key, out var value))
            {
                yield return new(key, value);
            }
        }
    }
}
