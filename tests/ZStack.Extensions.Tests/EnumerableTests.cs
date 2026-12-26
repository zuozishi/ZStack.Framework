namespace ZStack.Extensions.Tests;

public sealed class EnumerableTests
{
    [Fact]
    public void QueryStringEncodesKeysAndValuesAndPreservesOrderDuplicatesAndNulls()
    {
        KeyValuePair<string, string?>[] data = [new("a b", "张+&/%"), new("a b", null), new("?", "")];
        Assert.Equal("a%20b=%E5%BC%A0%2B%26%2F%25&a%20b=&%3F=", data.ToQueryString());
        Assert.Equal("a b=张+&/%&a b=&?=", data.ToQueryString(urlEncode: false));
        Assert.Empty(Array.Empty<KeyValuePair<string, int>>().ToQueryString());
        Assert.Throws<ArgumentException>(() => new Dictionary<string, string> { [""] = "x" }.ToQueryString());
    }

    [Fact]
    public async Task SequentialIterationsUseMatchingIndexesAndAwaitEachItem()
    {
        var source = new[] { "a", "b", "c" };
        var expected = new List<string>();
        source.ForEach((item, index) => expected.Add($"{index}={item}"));
        var seen = new List<string>();
        await source.ForEachAsync(async (item, index) =>
        {
            await Task.Yield();
            Assert.Equal(index, seen.Count);
            seen.Add($"{index}={item}");
        }, TestContext.Current.CancellationToken);
        Assert.Equal(["0=a", "1=b", "2=c"], expected);
        Assert.Equal(expected, seen);
    }

    [Fact]
    public async Task CancellationStopsBeforeReadingAnotherItemAndDisposesTheEnumerator()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var disposed = false;
        var reads = 0;

        IEnumerable<int> Read()
        {
            try
            {
                yield return ++reads;
                yield return ++reads;
            }
            finally
            {
                disposed = true;
            }
        }

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Read().ForEachAsync((item, index, token) =>
            {
                Assert.Equal(cancellation.Token, token);
                Assert.Equal(1, item);
                Assert.Equal(0, index);
                cancellation.Cancel();
                return Task.CompletedTask;
            }, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(disposed);
        Assert.Equal(1, reads);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Read().ForEachAsync((_, _) => Task.CompletedTask, cancellation.Token));
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task CallbackFailureIsPropagatedAndStopsTheSequence()
    {
        var calls = 0;
        var failure = new InvalidOperationException("Test");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Enumerable.Range(0, 3).ForEachAsync((_, _) =>
            {
                calls++;
                return Task.FromException(failure);
            }, TestContext.Current.CancellationToken));
        Assert.Same(failure, error);
        Assert.Equal(1, calls);
    }
}
