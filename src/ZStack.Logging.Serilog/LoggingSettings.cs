using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;

namespace ZStack.Logging.Serilog;

// 注册时读取一次。不按配置加载程序集、反射调用方法或在运行中切换输出位置。
internal sealed class LoggingSettings
{
    internal LogEventLevel Minimum { get; private init; }
    internal Dictionary<string, LogEventLevel> Overrides { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, string> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> SensitiveProperties { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal bool FromLogContext { get; private set; }
    internal List<Output> Outputs { get; } = [];

    internal static LoggingSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var root = configuration as IConfigurationSection ?? configuration.GetSection("Serilog");
        CheckObject(root, "MinimumLevel", "Using", "Enrich", "Properties", "SensitiveProperties", "WriteTo");
        var level = root.GetSection("MinimumLevel");
        if (level.Value is null)
        {
            CheckObject(level, "Default", "Override");
            if (level.GetSection("Default").GetChildren().Any())
            {
                throw Invalid("MinimumLevel.Default 必须是级别名称。");
            }
        }
        else if (level.GetChildren().Any())
        {
            throw Invalid("MinimumLevel 不能同时使用字符串和对象。");
        }
        var settings = new LoggingSettings
        {
            Minimum = Parse(level.Value ?? level["Default"], LogEventLevel.Information)
        };
        foreach (var item in Children(level.GetSection("Override")))
        {
            settings.Overrides.Add(item.Key, Parse(Required(item), LogEventLevel.Information));
        }
        foreach (var item in Children(root.GetSection("Properties")))
        {
            settings.Properties.Add(item.Key, Required(item));
        }
        foreach (var item in Children(root.GetSection("SensitiveProperties")))
        {
            settings.SensitiveProperties.Add(Required(item));
        }
        foreach (var item in Children(root.GetSection("Using")))
        {
            if (Required(item) is not ("Serilog.Sinks.Console" or "Serilog.Sinks.File"))
            {
                throw Invalid("Using 仅支持内置的 Console 和 File 程序集。请在代码中添加其他输出。");
            }
        }
        foreach (var item in Children(root.GetSection("Enrich")))
        {
            if (Required(item) != "FromLogContext")
            {
                throw Invalid("Enrich 仅支持 FromLogContext。");
            }
            settings.FromLogContext = true;
        }
        foreach (var item in Children(root.GetSection("WriteTo")))
        {
            var output = ReadOutput(item);
            if (output.Path is null && settings.Outputs.Any(o => o.Path is null))
            {
                throw Invalid("WriteTo 只能配置一个 Console 输出。");
            }
            settings.Outputs.Add(output);
        }
        if (!root.GetChildren().Any(c => c.Key.Equals("WriteTo", StringComparison.OrdinalIgnoreCase)))
        {
            settings.Outputs.Add(new Output());
        }
        return settings;
    }

    private static Output ReadOutput(IConfigurationSection item)
    {
        if (item.Value is null)
        {
            CheckObject(item, "Name", "Args");
        }
        var name = item.Value is null ? Required(item.GetSection("Name")) : Required(item);
        var args = item.GetSection("Args");
        var file = name.Equals("File", StringComparison.OrdinalIgnoreCase);
        if (file)
        {
            CheckObject(args, "path", "rollingInterval", "formatter", "outputTemplate", "restrictedToMinimumLevel");
        }
        else if (name.Equals("Console", StringComparison.OrdinalIgnoreCase))
        {
            CheckObject(args, "formatter", "outputTemplate", "restrictedToMinimumLevel");
        }
        else
        {
            throw Invalid("WriteTo 仅支持 Console 或 File。可通过代码注册其他输出。");
        }
        foreach (var arg in args.GetChildren())
        {
            Required(arg);
        }
        var formatter = args["formatter"];
        var template = args["outputTemplate"];
        if (formatter is not null && (template is not null ||
            formatter is not ("Json" or "Serilog.Formatting.Json.JsonFormatter, Serilog")))
        {
            throw Invalid("formatter 仅支持 Json，不能与 outputTemplate 同时使用。");
        }
        return new Output(file ? Required(args.GetSection("path")) : null,
            Parse(args["rollingInterval"], RollingInterval.Infinite),
            Parse(args["restrictedToMinimumLevel"], LogEventLevel.Verbose), formatter is not null, template);
    }

    private static T Parse<T>(string? text, T fallback) where T : struct, Enum
    {
        if (text is null)
        {
            return fallback;
        }
        if (!Enum.TryParse<T>(text, true, out var value) ||
            !value.ToString().Equals(text, StringComparison.OrdinalIgnoreCase) || !Enum.IsDefined(value))
        {
            throw Invalid(typeof(T) == typeof(LogEventLevel) ? "日志级别无效。" : "文件滚动周期无效。");
        }
        return value;
    }

    private static IEnumerable<IConfigurationSection> Children(IConfigurationSection section)
    {
        if (section.Value is not null)
        {
            throw Invalid("日志配置应为对象或列表。");
        }
        return section.GetChildren();
    }

    private static void CheckObject(IConfigurationSection section, params string[] fields)
    {
        if (Children(section).Any(s => !fields.Contains(s.Key, StringComparer.OrdinalIgnoreCase)))
        {
            throw Invalid("日志配置包含未知字段。");
        }
    }

    private static string Required(IConfigurationSection item)
    {
        if (string.IsNullOrWhiteSpace(item.Key) || string.IsNullOrWhiteSpace(item.Value) || item.GetChildren().Any())
        {
            throw Invalid("日志配置缺少必需值或格式错误。");
        }
        return item.Value;
    }

    internal static OptionsValidationException Invalid(string reason) =>
        new("Serilog", typeof(LoggingSettings), [reason]);

    internal sealed record Output(string? Path = null, RollingInterval Interval = RollingInterval.Infinite,
        LogEventLevel Minimum = LogEventLevel.Verbose, bool Json = false, string? Template = null);
}
