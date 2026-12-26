using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace ZStack.AspNetCore.OpenApi;

internal sealed class OpenApiSettings
{
    internal const string DefaultGroup = "default";

    public bool Enable { get; set; } = true;
    public bool EnableScalar { get; set; } = true;
    public Dictionary<string, string> Groups { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string[]? Environments { get; set; }
    public string? AuthorizationPolicy { get; set; }
    public string DocumentPath { get; set; } = "/openapi";
    public string ScalarPath { get; set; } = "/scalar";

    internal string DocumentPattern => DocumentPath + "/{documentName}.json";

    internal static OpenApiSettings Read(IConfigurationSection? section)
    {
        var settings = new OpenApiSettings();
        try
        {
            section?.Bind(settings, binder => binder.ErrorOnUnknownConfiguration = true);
        }
        catch (InvalidOperationException)
        {
            throw Invalid("OpenApi 包含未知字段或无效类型。");
        }

        var children = section?.GetChildren().ToArray() ?? [];
        if (section?.Value is not null || children.Any(child =>
            !child.Key.Equals(nameof(Groups), StringComparison.OrdinalIgnoreCase) &&
            !child.Key.Equals(nameof(Environments), StringComparison.OrdinalIgnoreCase) &&
            (child.GetChildren().Any() || !ValidText(child.Value))))
        {
            throw Invalid("OpenApi 需要有效的开关、路径和非空的授权策略名。");
        }

        if (settings.Groups is null || section?.GetSection(nameof(Groups)).Value is not null ||
            settings.Groups.Any(pair => !ValidGroup(pair.Key) || !ValidText(pair.Value)))
        {
            throw Invalid("OpenApi:Groups 需要由字母或数字开头的分组名和非空标题，分组名只允许英文字母、数字、点、下划线和短横线。");
        }
        settings.Groups.TryAdd(DefaultGroup, "默认");

        var environments = children.FirstOrDefault(child =>
            child.Key.Equals(nameof(Environments), StringComparison.OrdinalIgnoreCase));
        if (environments is not null &&
            (environments.Value is not null || settings.Environments is not { Length: > 0 } names ||
                environments.GetChildren().Where((child, i) => child.Key != i.ToString() || child.Value is null).Any() ||
                names.Any(name => !ValidText(name) || name.Contains('*')) ||
                names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length))
        {
            throw Invalid("OpenApi:Environments 需要非空且不重复的环境名数组，不支持通配符。");
        }

        if (!ValidPath(settings.DocumentPath) || !ValidPath(settings.ScalarPath) ||
            settings.DocumentPath.Equals(settings.ScalarPath, StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid("OpenApi:DocumentPath 和 ScalarPath 必须是不同的本地绝对路径，例如 /openapi 和 /scalar。");
        }
        return settings;
    }

    private static bool ValidGroup(string group) =>
        group.Length > 0 && char.IsAsciiLetterOrDigit(group[0]) &&
        group.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static bool ValidPath(string path) => path.StartsWith('/') &&
        path.Split('/').Skip(1).All(segment => segment.Length > 0 &&
            segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));

    private static bool ValidText(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim() == value && !value.Any(char.IsControl);

    private static OptionsValidationException Invalid(string message) =>
        new("OpenApi", typeof(OpenApiSettings), [message]);
}
