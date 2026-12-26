using static ZStack.QingTui.AspNetCore.Tests.WebhookFixture;

namespace ZStack.QingTui.AspNetCore.Tests;

public sealed class InboxTests
{
    private static readonly QingTuiDeliveryId Id = new("app", "domain", false, "message-1");

    [Fact]
    public async Task Concurrent_retries_join_success_and_one_cancelled_waiter_cannot_abort_owner()
    {
        var calls = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Work(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            return gate.Task.WaitAsync(token);
        }

        var inbox = new QingTuiMemoryInbox();
        var owner = inbox.DispatchAsync(Id, Work, Token);
        using var waiter = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var cancelled = inbox.DispatchAsync(Id, Work, waiter.Token);
        var duplicate = inbox.DispatchAsync(Id, Work, Token);
        await waiter.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.False(duplicate.IsCompleted);
        gate.SetResult();
        await Task.WhenAll(owner, duplicate).WaitAsync(TimeSpan.FromSeconds(5), Token);
        await inbox.DispatchAsync(Id, Work, Token);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Failed_owner_releases_claim_with_no_false_success_for_concurrent_retries()
    {
        var inbox = new QingTuiMemoryInbox();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = inbox.DispatchAsync(Id, _ => gate.Task, Token);
        var duplicate = inbox.DispatchAsync(Id, _ => Task.CompletedTask, Token);
        gate.SetException(new ArithmeticException());
        await Assert.ThrowsAsync<ArithmeticException>(() => owner);
        await Assert.ThrowsAsync<InvalidOperationException>(() => duplicate);
        var calls = 0;
        await inbox.DispatchAsync(Id, _ =>
        {
            calls++;
            return Task.CompletedTask;
        }, Token);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Capacity_and_expiry_never_evict_an_in_progress_delivery()
    {
        var clock = new TestClock();
        var inbox = new QingTuiMemoryInbox(1, TimeSpan.FromMinutes(1), clock);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = inbox.DispatchAsync(Id, _ => gate.Task, Token);
        var second = Id with { Id = "message-2" };
        clock.Tick();
        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.DispatchAsync(second, _ => Task.CompletedTask, Token));
        gate.SetResult();
        await owner;
        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.DispatchAsync(second, _ => Task.CompletedTask, Token));
        clock.Tick();
        await inbox.DispatchAsync(second, _ => Task.CompletedTask, Token);
    }

    private sealed class TestClock : TimeProvider
    {
        private long _seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => _seconds;
        public void Tick() => _seconds += 60;
    }
}
