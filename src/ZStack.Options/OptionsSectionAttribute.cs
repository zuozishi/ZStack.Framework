namespace ZStack.Options;

/// <summary>为显式注册的选项类型指定默认配置节路径。</summary>
/// <param name="key">配置节路径，嵌套节用冒号分隔。</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class OptionsSectionAttribute(string key) : Attribute
{
    /// <summary>配置节路径。</summary>
    public string Key { get; } = key;
}
