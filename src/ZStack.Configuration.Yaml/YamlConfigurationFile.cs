using System.Globalization;
using System.Text;
using Microsoft.Extensions.Configuration;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace ZStack.Configuration.Yaml;

// 只消费语法事件，不构造 YAML 对象图，不解析类型或展开别名。
internal sealed class YamlConfigurationFile(string file, IParser parser)
{
    private const int MaxDepth = 64;
    private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, string?>? Read(string file)
    {
        if (Path.GetExtension(file).ToLowerInvariant() is not (".yaml" or ".yml"))
        {
            return null;
        }

        using var reader = new StreamReader(file, new UTF8Encoding(true, true));
        try
        {
            return new YamlConfigurationFile(file, new Parser(reader)).Parse();
        }
        catch (YamlException error)
        {
            // 解析器的消息和内部异常可能包含配置原文。
            throw Invalid(file, error.Start, "请检查 YAML 语法、别名和文档数量");
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidDataException($"无法解析 YAML 配置文件“{file}”，请检查文件编码和格式。");
        }
    }

    private Dictionary<string, string?> Parse()
    {
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        var root = ReadNode();
        if (root is not MappingStart)
        {
            throw Invalid(file, root.Start, "根节点必须是映射");
        }

        ReadMapping(null, 1);
        parser.Consume<DocumentEnd>();
        parser.Consume<StreamEnd>();
        return _values;
    }

    private NodeEvent ReadNode()
    {
        var node = parser.Consume<NodeEvent>();
        if (!node.Anchor.IsEmpty || !node.Tag.IsEmpty)
        {
            throw Invalid(file, node.Start, "不支持锚点或显式标签");
        }
        return node;
    }

    private void ReadMapping(string? prefix, int depth)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = ReadNode();
            if (key is not Scalar { Value: var name } || string.IsNullOrWhiteSpace(name) ||
                name == "<<" || name.Contains(':') || name.Any(char.IsControl))
            {
                throw Invalid(file, key.Start, "键须为非空标量，不支持合并键、冒号或控制字符");
            }
            if (!keys.Add(name))
            {
                throw Invalid(file, key.Start, "同一映射中的键重复");
            }
            ReadValue(prefix is null ? name : ConfigurationPath.Combine(prefix, name), depth);
        }

        if (prefix is not null && keys.Count == 0)
        {
            _values.Add(prefix, null);
        }
    }

    private void ReadValue(string path, int depth)
    {
        var node = ReadNode();
        if (node is Scalar scalar)
        {
            var isNull = scalar.Style == ScalarStyle.Plain && scalar.Value is "" or "~" or "null" or "Null" or "NULL";
            _values.Add(path, isNull ? null : scalar.Value);
            return;
        }
        if (depth >= MaxDepth)
        {
            throw Invalid(file, node.Start, $"嵌套最多 {MaxDepth} 层");
        }
        if (node is MappingStart)
        {
            ReadMapping(path, depth + 1);
            return;
        }

        var index = 0;
        while (!parser.TryConsume<SequenceEnd>(out _))
        {
            ReadValue(ConfigurationPath.Combine(path, index.ToString(CultureInfo.InvariantCulture)), depth + 1);
            index++;
        }
        if (index == 0)
        {
            // 与 JSON 提供器的空数组表示一致，不清除较低优先级来源中的子键。
            _values.Add(path, string.Empty);
        }
    }

    private static InvalidDataException Invalid(string file, Mark position, string reason) =>
        new($"无法解析 YAML 配置文件“{file}”第 {position.Line} 行第 {position.Column} 列，{reason}。");
}
