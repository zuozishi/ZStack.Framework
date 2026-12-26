namespace ZStack.Ids;

/// <summary>为单个 ID 空间生成唯一正整数。一次失败不会返回替代值。</summary>
public interface IIdGenerator
{
    /// <summary>生成下一个 ID。时间、序列或租约不满足要求时抛出异常。</summary>
    long NextId();
}
