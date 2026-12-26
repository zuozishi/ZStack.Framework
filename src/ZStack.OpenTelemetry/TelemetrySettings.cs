using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using OpenTelemetry.Exporter;

namespace ZStack.OpenTelemetry;

internal sealed class TelemetrySettings
{
    public string? ServiceName { get; set; }
    public string? ServiceNameSpace { get; set; }
    public string? ServiceVersion { get; set; }
    public double SamplingRatio { get; set; } = 1;
    public string[] Traces { get; set; } = [];
    public string[] Metrics { get; set; } = [];
    internal string InstanceId { get; } = Guid.NewGuid().ToString();
    internal OtlpDestination? Destination { get; private set; }

    internal static TelemetrySettings Read(IConfiguration configuration)
    {
        var section = configuration.GetSection("OpenTelemetry");
        var settings = new TelemetrySettings();
        try
        {
            section.Bind(settings, binder => binder.ErrorOnUnknownConfiguration = true);
        }
        catch (InvalidOperationException)
        {
            // 绑定异常可能包含配置原值。
            throw Invalid("OpenTelemetry 包含未知字段或无效类型。");
        }

        if (section.Value is not null || !double.IsFinite(settings.SamplingRatio) || settings.SamplingRatio is < 0 or > 1)
        {
            throw Invalid("OpenTelemetry 应为对象，SamplingRatio 必须在 0 到 1 之间。");
        }
        settings.ServiceName = Text(configuration["OTEL_SERVICE_NAME"] ?? settings.ServiceName, "ServiceName");
        settings.ServiceNameSpace = Text(settings.ServiceNameSpace, "ServiceNameSpace");
        settings.ServiceVersion = Text(settings.ServiceVersion, "ServiceVersion")
            ?? Assembly.GetEntryAssembly()?.GetName().Version?.ToString();
        settings.Traces = Names(section.GetSection("Traces"), settings.Traces);
        settings.Metrics = Names(section.GetSection("Metrics"), settings.Metrics);
        settings.Destination = OtlpDestination.Read(configuration);
        return settings;
    }

    private static string? Text(string? value, string key) =>
        value is null || Valid(value) ? value : throw Invalid($"{key} 不能为空，也不能有首尾空白或控制字符。");

    private static bool Valid(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim() == value && !value.Any(char.IsControl);

    private static string[] Names(IConfigurationSection section, string[]? names)
    {
        // Binder 会将对象的属性按顺序当成数组项。显式检查索引，拒绝误写的节名和隐式通配订阅。
        if (names is null || section.Value is not null ||
            section.GetChildren().Where((child, i) => child.Key != i.ToString() || child.Value is null).Any() ||
            names.Any(name => !Valid(name) || name.Contains('*')) ||
            names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
        {
            throw Invalid($"{section.Path} 必须是不重复的非空名称数组，不支持通配符。");
        }
        return names;
    }

    internal static OptionsValidationException Invalid(string message) =>
        new("OpenTelemetry", typeof(TelemetrySettings), [message]);
}

internal sealed record OtlpDestination(Uri Endpoint, OtlpExportProtocol Protocol)
{
    public static OtlpDestination? Read(IConfiguration configuration)
    {
        var value = configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var protocol = configuration["OTEL_EXPORTER_OTLP_PROTOCOL"]?.Trim().ToLowerInvariant() switch
        {
            null or "" or "grpc" => OtlpExportProtocol.Grpc,
            "http/protobuf" => OtlpExportProtocol.HttpProtobuf,
            _ => throw TelemetrySettings.Invalid("OTEL_EXPORTER_OTLP_PROTOCOL 仅支持 grpc 和 http/protobuf。")
        };
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !uri.IsWellFormedOriginalString() || uri.Port == 0 || uri.UserInfo.Length > 0 ||
            uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            (protocol == OtlpExportProtocol.Grpc && uri.AbsolutePath != "/"))
        {
            throw TelemetrySettings.Invalid("OTEL_EXPORTER_OTLP_ENDPOINT 需为 HTTP(S) 基址，不含凭据、查询或片段。gRPC 仅支持根路径。");
        }
        return new OtlpDestination(uri, protocol);
    }

    public void Configure(OtlpExporterOptions options, string signal)
    {
        options.Protocol = Protocol;
        options.Endpoint = Protocol == OtlpExportProtocol.Grpc
            ? Endpoint
            : new Uri($"{Endpoint.AbsoluteUri.TrimEnd('/')}/v1/{signal}");
    }
}
