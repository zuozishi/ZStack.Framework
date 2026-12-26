using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Configuration;
using Serilog.Core;
using Serilog.Formatting;
using Serilog.Formatting.Display;
using Serilog.Formatting.Json;

namespace ZStack.Logging.Serilog;

/// <summary>为当前宿主显式启用 Serilog。每个宿主独立管理输出和生命周期。</summary>
public static class SerilogExtensions
{
    private const string TextFormat =
        "[{Timestamp:yyyy-MM-dd HH:mm:ss} {Level:u3}][{ShortSourceContext}][{TraceId}] {Message:lj} {ExceptionType}{NewLine}";

    /// <summary>从根配置的 Serilog 节或指定节读取设置。回调只接收脱敏后的事件。</summary>
    public static IServiceCollection AddZStackSerilog(this IServiceCollection services, IConfiguration configuration,
        Action<IServiceProvider, LoggerSinkConfiguration>? configureSinks = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var settings = LoggingSettings.Read(configuration);
        if (services.Any(d => !d.IsKeyedService &&
            (d.ServiceType == typeof(LoggingSettings) || d.ServiceType == typeof(global::Serilog.ILogger))))
        {
            throw new InvalidOperationException("同一宿主只能注册一个 Serilog 日志管道。");
        }
        services.AddSingleton(settings);
        return services.AddSerilog((provider, logger) =>
        {
            var directory = provider.GetService<IHostEnvironment>()?.ContentRootPath ?? AppContext.BaseDirectory;
            Configure(logger, settings, directory, configureSinks is null ? null : output => configureSinks(provider, output));
        }, preserveStaticLogger: true, writeToProviders: false);
    }

    /// <summary>无宿主时从配置创建独立日志实例，文件相对应用目录。调用方负责释放。</summary>
    public static Logger CreateZStackSerilog(this IConfiguration configuration,
        Action<LoggerSinkConfiguration>? configureSinks = null)
    {
        var logger = new LoggerConfiguration();
        Configure(logger, LoggingSettings.Read(configuration), AppContext.BaseDirectory, configureSinks);
        return logger.CreateLogger();
    }

    private static void Configure(LoggerConfiguration logger, LoggingSettings settings, string directory,
        Action<LoggerSinkConfiguration>? configureSinks)
    {
        logger.MinimumLevel.Is(settings.Minimum);
        foreach (var (source, level) in settings.Overrides)
        {
            logger.MinimumLevel.Override(source, level);
        }
        foreach (var (key, value) in settings.Properties)
        {
            logger.Enrich.WithProperty(key, value);
        }
        if (settings.FromLogContext)
        {
            logger.Enrich.FromLogContext();
        }

        // 仅入口负责分类级别。所有输出共用同一个脱敏边界，避免回调或任务控制台收到原始事件。
        var output = new LoggerConfiguration().MinimumLevel.Verbose();
        if (settings.Outputs.Count == 0 && configureSinks is null)
        {
            throw LoggingSettings.Invalid("WriteTo 为空且未注册其他输出。");
        }
        var files = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        try
        {
            foreach (var sink in settings.Outputs)
            {
                ITextFormatter format = sink.Json
                    ? new JsonFormatter(renderMessage: true, formatProvider: CultureInfo.InvariantCulture)
                    : new MessageTemplateTextFormatter(sink.Template ?? TextFormat, CultureInfo.InvariantCulture);
                if (sink.Path is null)
                {
                    output.WriteTo.Console(format, sink.Minimum);
                }
                else
                {
                    string path;
                    try
                    {
                        path = Path.GetFullPath(sink.Path, directory);
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        throw LoggingSettings.Invalid("File 输出路径无效。");
                    }
                    if (Directory.Exists(path) || !files.Add(path))
                    {
                        throw LoggingSettings.Invalid("File 需要独立的文件路径，不能指定目录或重复输出。");
                    }
                    output.WriteTo.File(format, path, sink.Minimum,
                        fileSizeLimitBytes: null, rollingInterval: sink.Interval, retainedFileCountLimit: null);
                }
            }
            configureSinks?.Invoke(output.WriteTo);
        }
        catch
        {
            // 释放回调失败前已打开的文件和接收器。
            output.CreateLogger().Dispose();
            throw;
        }
        logger.WriteTo.Sink(new RedactingSink(output.CreateLogger(), settings.SensitiveProperties));
    }
}
