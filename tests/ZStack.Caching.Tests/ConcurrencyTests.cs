using Microsoft.Extensions.DependencyInjection;

namespace ZStack.Caching.Tests;

public sealed class ConcurrencyTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConcurrentMissesLoadOnceWhileAnotherKeyCanProgress()
    {
        using var provider = new ServiceCollection().AddZStackMemoryCache().BuildServiceProvider();
        var cache = provider.GetRequiredService<IZStackCache>();
        var ready = new TaskCompletionSource<int[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var work = Enumerable.Range(0, 32).Select(_ => cache.GetOrCreateAsync("items", ct =>
        {
            Interlocked.Increment(ref calls);
            return ready.Task.WaitAsync(ct);
        }, cancellationToken: Token)).ToArray();
        Assert.Equal(7, await cache.GetOrCreateAsync("other", _ => Task.FromResult(7), cancellationToken: Token)
            .WaitAsync(TimeSpan.FromSeconds(5), Token));
        ready.SetResult([9]);
        var results = await Task.WhenAll(work).WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(1, calls);
        Assert.Equal(32, results.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.All(results, value => Assert.Equal(9, Assert.Single(value)));
    }

    [Fact]
    public async Task CancelledWaiterDoesNotCancelOwnerOrLeaveAStaleFill()
    {
        using var provider = new ServiceCollection().AddZStackMemoryCache().BuildServiceProvider();
        var cache = provider.GetRequiredService<IZStackCache>();
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = cache.GetOrCreateAsync("one", _ => ready.Task, cancellationToken: Token);
        using var waiter = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var pending = cache.GetOrCreateAsync<int>("one", _ => throw new InvalidOperationException(), cancellationToken: waiter.Token);
        await waiter.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        var removal = cache.RemoveAsync("one", Token);
        ready.SetResult(12);
        Assert.Equal(12, await first);
        await removal.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.False((await cache.GetAsync<int>("one", Token)).Found);
    }

    [Fact]
    public async Task RecursiveLoadFailsInsteadOfWaitingForItself()
    {
        using var provider = new ServiceCollection().AddZStackMemoryCache().BuildServiceProvider();
        var cache = provider.GetRequiredService<IZStackCache>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetOrCreateAsync("private-key", ct =>
                cache.GetOrCreateAsync("second", async inner =>
                {
                    await Task.Yield();
                    await cache.RemoveAsync("private-key", inner);
                    return 1;
                }, cancellationToken: ct), cancellationToken: deadline.Token));
        Assert.DoesNotContain("private-key", error.Message);
        Assert.Equal(7, await cache.GetOrCreateAsync("private-key", _ => Task.FromResult(7), cancellationToken: Token));
    }

    [Fact]
    public async Task FailedOrCancelledFactoryDoesNotPoisonKey()
    {
        using var provider = new ServiceCollection().AddZStackMemoryCache().BuildServiceProvider();
        var cache = provider.GetRequiredService<IZStackCache>();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetOrCreateAsync<int>("one", _ => throw new InvalidOperationException(), cancellationToken: Token));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.GetOrCreateAsync("one", async _ =>
            {
                await cancel.CancelAsync();
                return 1;
            }, cancellationToken: cancel.Token));
        Assert.Equal(2, await cache.GetOrCreateAsync("one", _ => Task.FromResult(2), cancellationToken: Token));
    }

    [Fact]
    public async Task InvalidInputsAndPreCancelledOperationsDoNotMutateCache()
    {
        using var provider = new ServiceCollection().AddZStackMemoryCache().BuildServiceProvider();
        var cache = provider.GetRequiredService<IZStackCache>();
        var cancelled = new CancellationToken(true);
        await cache.SetAsync("one", 1, cancellationToken: Token);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.GetAsync<int>(" ", Token));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cache.GetAsync<int>("\ud800", Token));
        foreach (var policy in new CacheExpiration[]
        {
            new(TimeSpan.Zero), new(TimeSpan.FromTicks(1)), new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2))
        })
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => cache.SetAsync("one", 2, policy, Token));
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.SetAsync("one", 2, cancellationToken: cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.RemoveAsync("one", cancelled));
        Assert.Equal(1, (await cache.GetAsync<int>("one", Token)).Value);
    }
}
