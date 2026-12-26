namespace ZStack.QingTui.AspNetCore;

/// <summary>指定一条回调路由所属的应用、接收范围和处理预算。</summary>
public abstract class QingTuiCallbackOptions
{
    /// <summary>该路由唯一允许的轻推应用标识。</summary>
    public required string AppId { get; init; }

    /// <summary>固定的企业标识。留空时接收该应用各企业的数据，去重仍按企业隔离。</summary>
    public string? DomainId { get; init; }

    /// <summary>单个请求的最大字节数，默认 256 KiB。</summary>
    public int MaxRequestBytes { get; init; } = 256 * 1024;

    /// <summary>业务通知的处理预算，默认 4 秒。用户消息须小于 5 秒。</summary>
    public TimeSpan ProcessingTimeout { get; init; } = TimeSpan.FromSeconds(4);

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(AppId);
        if (DomainId is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(DomainId);
        }
        if (ProcessingTimeout <= TimeSpan.Zero || ProcessingTimeout > TimeSpan.FromMilliseconds(int.MaxValue))
        {
            throw new ArgumentOutOfRangeException(nameof(ProcessingTimeout));
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxRequestBytes);
    }
}

/// <summary>用户对话消息服务器的校验、解密和投递设置。</summary>
public sealed class QingTuiMessageCallbackOptions : QingTuiCallbackOptions
{
    /// <summary>消息服务器配置的签名 Token，与应用访问令牌无关。</summary>
    public required string VerificationToken { get; init; }

    /// <summary>按目标部署的密文格式配置。必须可并发使用。</summary>
    public required IQingTuiMessageCodec Codec { get; init; }

    /// <summary>请求签名时间戳与服务器时间允许的偏差，默认 5 分钟。</summary>
    public TimeSpan TimestampTolerance { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>智能助理事件订阅设置。</summary>
public sealed class QingTuiEventCallbackOptions : QingTuiCallbackOptions
{
    /// <summary>由宿主注册的具名策略，必须认证实际调用来源，验证请求也会执行。</summary>
    public required string AuthorizationPolicy { get; init; }
}
