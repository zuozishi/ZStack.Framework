namespace ZStack.AspNetCore.UnifyResult;

/// <summary>对控制器或操作启用统一 JSON 响应。操作上的提供器优先。</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class UnifyResultAttribute : Attribute
{
    /// <summary>使用默认提供器。</summary>
    public UnifyResultAttribute() { }

    /// <summary>使用宿主注册的具名提供器。</summary>
    public UnifyResultAttribute(string providerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        ProviderName = providerName;
    }

    /// <summary>提供器名称。空引用表示使用默认提供器。</summary>
    public string? ProviderName { get; }
}

/// <summary>禁用该控制器或操作的统一响应，优先于启用标记。</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class NonUnifyAttribute : Attribute;
