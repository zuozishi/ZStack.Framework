using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace ZStack.Extensions;

/// <summary>按 <see cref="UpdateableAttribute"/> 选择属性并比较对象。</summary>
public static class ObjectExtensions
{
    private static readonly ConditionalWeakTable<Type, PropertyRule[]> Rules = new();

    /// <summary>比较同一类型的两个类实例。默认不修改对象，显式回写时仅复制变化项的原始值。</summary>
    /// <remarks>先完成所有比较和可写性检查，再顺序调用公开 setter。业务 setter 的异常不会自动回滚。</remarks>
    [RequiresUnreferencedCode("需要保留参与比较的公开属性、特性以及 JSON 序列化元数据。")]
    [RequiresDynamicCode("JSON 比较需要为运行时类型创建序列化器。")]
    public static ValueDiffList Diff(this object current, object next, bool updateValue = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(next);
        var type = current.GetType();
        if (!type.IsClass || next.GetType() != type)
        {
            throw new ArgumentException("比较对象必须是同一运行时类型的类实例。", nameof(next));
        }

        var changes = new List<ValueDiffItem>();
        List<(PropertyInfo Property, object? Value)>? writes = updateValue ? [] : null;
        foreach (var rule in Rules.GetValue(type, GetRules))
        {
            var property = rule.Property;
            var oldValue = property.GetValue(current);
            var newValue = property.GetValue(next);
            string? oldText;
            string? newText;
            if (rule.IsJson)
            {
                var oldJson = JsonSerializer.SerializeToElement(oldValue);
                var newJson = JsonSerializer.SerializeToElement(newValue);
                if (JsonElement.DeepEquals(oldJson, newJson))
                {
                    continue;
                }
                oldText = oldValue is null ? null : oldJson.GetRawText();
                newText = newValue is null ? null : newJson.GetRawText();
            }
            else
            {
                if (Equals(oldValue, newValue))
                {
                    continue;
                }
                oldText = Format(oldValue);
                newText = Format(newValue);
            }

            changes.Add(new ValueDiffItem(property, rule.Display(oldText), rule.Display(newText)));
            if (writes is not null)
            {
                if (property.SetMethod is not { IsPublic: true } setter ||
                    setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)))
                {
                    throw new InvalidOperationException($"属性 {property.Name} 缺少可回写的公开 setter。");
                }
                writes.Add((property, newValue));
            }
        }

        if (writes is not null)
        {
            foreach (var (property, value) in writes)
            {
                property.SetValue(current, value);
            }
        }
        return new ValueDiffList(type, changes);
    }

    private static PropertyRule[] GetRules(Type type)
    {
        var defaults = type.GetCustomAttribute<UpdateableAttribute>();
        var rules = new List<PropertyRule>();
        foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                     .OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (property.GetMethod is not { IsPublic: true } || property.GetIndexParameters().Length != 0)
            {
                continue;
            }

            var selection = property.GetCustomAttribute<UpdateableAttribute>() ?? defaults;
            if (selection is null || selection.IsIgnore)
            {
                continue;
            }

            var mappings = property.GetCustomAttributes<ValueMappingAttribute>()
                .Select(m => (Origin: Format(m.Origin), Value: Format(m.Value)))
                .ToArray();
            if (mappings.Select(m => m.Origin).Distinct(StringComparer.Ordinal).Count() != mappings.Length)
            {
                throw new InvalidOperationException($"属性 {property.Name} 的显示值映射包含重复原值。");
            }
            rules.Add(new PropertyRule(property, selection.IsJson, mappings));
        }
        return rules.ToArray();
    }

    private static string? Format(object? value) => value switch
    {
        null => null,
        DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset instant => instant.ToString("O", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)
    };

    private sealed record PropertyRule(PropertyInfo Property, bool IsJson, (string? Origin, string? Value)[] Mappings)
    {
        internal string? Display(string? text)
        {
            foreach (var mapping in Mappings)
            {
                if (text == mapping.Origin)
                {
                    return mapping.Value;
                }
            }
            return text;
        }
    }
}
