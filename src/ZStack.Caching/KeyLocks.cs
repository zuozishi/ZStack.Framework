namespace ZStack.Caching;

/// <summary>只保留正在使用或仍有等待者的键。各宿主互相独立。</summary>
internal sealed class KeyLocks
{
    private readonly Dictionary<string, Gate> _active = [];
    private readonly AsyncLocal<Load?> _current = new();

    public async Task<T> LoadAsync<T>(string key, Func<CancellationToken, Task<T>> factory, CancellationToken token)
    {
        var load = new Load(key, _current.Value);
        _current.Value = load;
        try
        {
            return await factory(token);
        }
        finally
        {
            load.Active = false;
            _current.Value = load.Parent;
        }
    }

    public async ValueTask<IDisposable> EnterAsync(string key, CancellationToken token)
    {
        // 回源委托可能再次调用缓存。发现同一异步调用链已持有此键时直接报错，避免等待自己。
        for (var load = _current.Value; load is not null; load = load.Parent)
        {
            if (load.Active && load.Key == key)
            {
                throw new InvalidOperationException("回源工厂不得递归获取、写入或删除当前正在回源的键。");
            }
        }
        Gate gate;
        lock (_active)
        {
            if (!_active.TryGetValue(key, out gate!))
            {
                _active.Add(key, gate = new Gate());
            }
            gate.Users++;
        }
        try
        {
            await gate.Semaphore.WaitAsync(token);
            return new Lease(this, key, gate);
        }
        catch
        {
            ReleaseReference(key, gate);
            throw;
        }
    }

    private void ReleaseReference(string key, Gate gate)
    {
        lock (_active)
        {
            if (--gate.Users == 0)
            {
                _active.Remove(key);
                gate.Semaphore.Dispose();
            }
        }
    }

    private sealed record Load(string Key, Load? Parent)
    {
        public volatile bool Active = true;
    }

    private sealed class Gate
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int Users;
    }

    private sealed class Lease(KeyLocks owner, string key, Gate gate) : IDisposable
    {
        public void Dispose()
        {
            gate.Semaphore.Release();
            owner.ReleaseReference(key, gate);
        }
    }
}
