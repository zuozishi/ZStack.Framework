namespace ZStack.QingTui.AspNetCore;

/// <summary>按应用、企业和投递类型隔离的去重键。</summary>
/// <param name="AppId">应用 ID。</param>
/// <param name="DomainId">企业 ID。</param>
/// <param name="IsEvent">智能助理事件为 true，用户消息为 false。</param>
/// <param name="Id">事件 ID 或消息 ID。</param>
public readonly record struct QingTuiDeliveryId(string AppId, string DomainId, bool IsEvent, string Id);

/// <summary>回调收件箱。在提交成功后才确认，失败应抛出异常并允许下一次投递。</summary>
public interface IQingTuiCallbackInbox
{
    /// <summary>合并相同标识的并发投递，成功完成的重复投递不再调用 handle。</summary>
    Task DispatchAsync(QingTuiDeliveryId delivery, Func<CancellationToken, Task> handle, CancellationToken cancellationToken);
}

/// <summary>有界进程内收件箱。多进程或需要跨重启去重时请替换为持久化实现。</summary>
public sealed class QingTuiMemoryInbox : IQingTuiCallbackInbox
{
    private readonly int _capacity;
    private readonly TimeSpan _retention;
    private readonly TimeProvider _clock;
    private readonly Dictionary<QingTuiDeliveryId, TaskCompletionSource<bool>> _pending = [];
    private readonly Queue<(QingTuiDeliveryId Delivery, long CompletedAt)> _completed = new();

    /// <summary>默认最多保存一万条，成功后保留 15 分钟。容量耗尽时拒绝新消息，旧记录到期后再接收。</summary>
    public QingTuiMemoryInbox(int capacity = 10000, TimeSpan? retention = null, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _retention = retention ?? TimeSpan.FromMinutes(15);
        if (_retention <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retention));
        }
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    public async Task DispatchAsync(QingTuiDeliveryId delivery, Func<CancellationToken, Task> handle,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        cancellationToken.ThrowIfCancellationRequested();

        TaskCompletionSource<bool> completion;
        bool owner;
        lock (_pending)
        {
            while (_completed.TryPeek(out var head) && _clock.GetElapsedTime(head.CompletedAt) >= _retention)
            {
                _pending.Remove(_completed.Dequeue().Delivery);
            }
            owner = !_pending.TryGetValue(delivery, out completion!);
            if (owner)
            {
                if (_pending.Count >= _capacity)
                {
                    throw new InvalidOperationException("回调收件箱已满。");
                }
                completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending.Add(delivery, completion);
            }
        }
        if (!owner)
        {
            if (!await completion.Task.WaitAsync(cancellationToken))
            {
                throw new InvalidOperationException("原投递未完成。");
            }
            return;
        }

        try
        {
            await handle(cancellationToken);
            lock (_pending)
            {
                _completed.Enqueue((delivery, _clock.GetTimestamp()));
            }
            completion.TrySetResult(true);
        }
        catch
        {
            lock (_pending)
            {
                _pending.Remove(delivery);
            }
            completion.TrySetResult(false);
            throw;
        }
    }
}
