using System.Reflection;

namespace ZStack.Extensions;

/// <summary>一次比较的只读快照。值为应用显示映射后的文本。</summary>
public sealed class ValueDiffList
{
    internal ValueDiffList(Type type, List<ValueDiffItem> items)
    {
        Type = type;
        Items = items.AsReadOnly();
    }

    /// <summary>两个对象共同的运行时类型。</summary>
    public Type Type { get; }

    /// <summary>按属性名序号顺序排列的变化项。</summary>
    public IReadOnlyList<ValueDiffItem> Items { get; }

    /// <summary>是否至少有一项变化。</summary>
    public bool HasChange => Items.Count != 0;

    /// <summary>是否包含指定名称的变化项，区分大小写。</summary>
    public bool Contains(string propertyName) => Items.Any(item => item.Property.Name == propertyName);
}

/// <summary>单个属性的显示值变化。即使两端的显示值相同，原始值也可能不同。</summary>
public sealed class ValueDiffItem
{
    internal ValueDiffItem(PropertyInfo property, string? originValue, string? currentValue)
    {
        Property = property;
        OriginValue = originValue;
        CurrentValue = currentValue;
    }

    /// <summary>发生变化的属性。</summary>
    public PropertyInfo Property { get; }

    /// <summary>原对象的显示值。</summary>
    public string? OriginValue { get; }

    /// <summary>新对象的显示值。</summary>
    public string? CurrentValue { get; }
}
