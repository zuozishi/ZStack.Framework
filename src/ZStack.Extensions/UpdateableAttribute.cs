namespace ZStack.Extensions;

/// <summary>标在类上时默认比较其公开实例属性，标在属性上时覆盖类的选择。</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property)]
public sealed class UpdateableAttribute : Attribute
{
    /// <summary>跳过本属性。用于类时仅比较单独标记为可更新的属性。</summary>
    public bool IsIgnore { get; init; }

    /// <summary>将属性值序列化为 JSON，按结构比较。用于类时作为未单独标记的属性的默认值。</summary>
    public bool IsJson { get; init; }
}

/// <summary>将差异中的原始显示文本替换为指定值，不参与相等判断和回写。</summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = true)]
public sealed class ValueMappingAttribute(object? origin, object? value) : Attribute
{
    /// <summary>待匹配的值，可以是 null。</summary>
    public object? Origin { get; } = origin;

    /// <summary>匹配时用于显示的值。</summary>
    public object? Value { get; } = value;
}
