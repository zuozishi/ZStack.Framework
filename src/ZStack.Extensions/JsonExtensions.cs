using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ZStack.Extensions;

/// <summary>按预期根节点类型解析 JSON。格式错误、重名键、空值及类型不匹配均返回 false。</summary>
public static class JsonExtensions
{
    /// <summary>尝试读取 JSON 对象。</summary>
    public static bool TryToJsonObject(this string? json, [NotNullWhen(true)] out JsonObject? value)
        => TryParse(json, out value);

    /// <summary>尝试读取 JSON 数组。</summary>
    public static bool TryToJsonArray(this string? json, [NotNullWhen(true)] out JsonArray? value)
        => TryParse(json, out value);

    /// <summary>尝试读取 JSON 字符串、数字或布尔值。JSON null 没有对应的值节点。</summary>
    public static bool TryToJsonValue(this string? json, [NotNullWhen(true)] out JsonValue? value)
        => TryParse(json, out value);

    private static bool TryParse<T>(string? json, [NotNullWhen(true)] out T? value) where T : JsonNode
    {
        value = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }
        try
        {
            var options = new JsonDocumentOptions { AllowDuplicateProperties = false };
            value = JsonNode.Parse(json, documentOptions: options) as T;
            return value is not null;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            // 输入字符串含有无法转为 UTF-8 的孤立代理项。
            return false;
        }
    }
}
