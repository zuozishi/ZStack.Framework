using Microsoft.Extensions.DependencyInjection;
using SqlSugar;

namespace ZStack.SqlSugar.Tests;

public sealed class QueryTests : IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly DatabaseFixture _db = new();

    [Fact]
    public async Task LocalTransactionCommitsAndRepositoryParticipatesInRollback()
    {
        _db.Seed("Main");
        using var host = _db.CreateBuilder("Main").Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var repository = scope.ServiceProvider.GetRequiredService<DbRepository<OrderRow>>();
        await db.ExecuteInTransactionAsync(async (client, ct) =>
        {
            Assert.Same(db, client);
            Assert.NotNull(client.Ado.Transaction);
            await repository.InsertAsync(new OrderRow { Id = 4, Label = "paid" }, ct);
        }, Token);
        Assert.Null(db.Ado.Transaction);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.ExecuteInTransactionAsync(async (_, ct) =>
            {
                await repository.InsertAsync(new OrderRow { Id = 5, Label = "returned" }, ct);
                throw new InvalidOperationException("rejected");
            }, Token));

        Assert.Equal("rejected", exception.Message);
        Assert.Null(db.Ado.Transaction);
        Assert.Equal(4, await db.Queryable<OrderRow>().CountAsync(Token));
        Assert.Equal("paid", (await repository.GetByIdAsync(4, Token)).Label);
    }

    [Fact]
    public async Task CancellationAfterWriteRollsBackAndLeavesClientUsable()
    {
        _db.Seed("Main");
        using var host = _db.CreateBuilder("Main").Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            db.ExecuteInTransactionAsync(async (client, ct) =>
            {
                await client.Insertable(new OrderRow { Id = 4, Label = "cancelled" }).ExecuteCommandAsync(ct);
                await cancel.CancelAsync();
            }, cancel.Token));
        Assert.Null(db.Ado.Transaction);
        Assert.Null(db.Ado.CancellationToken);
        Assert.Equal(3, await db.Queryable<OrderRow>().CountAsync(Token));
    }

    [Fact]
    public async Task NestedTransactionDoesNotInterfereWithCaller()
    {
        _db.Seed("Main");
        using var host = _db.CreateBuilder("Main").Build();
        await using var scope = host.Services.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        await client.Ado.BeginTranAsync();
        var transaction = client.Ado.Transaction;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.ExecuteInTransactionAsync((_, _) => Task.CompletedTask, Token));
        Assert.NotNull(transaction);
        Assert.Same(transaction, client.Ado.Transaction);
        await client.Ado.RollbackTranAsync();
    }

    [Fact]
    public async Task StableOrderAndProjectionWorkForBothSyncAndAsyncPages()
    {
        _db.Seed("Main");
        using var host = _db.CreateBuilder("Main").Build();
        await using var scope = host.Services.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        ISugarQueryable<OrderRow> Orders() => client.Queryable<OrderRow>().OrderBy(o => o.Id);
        var first = Orders().ToPagedList(1, 2);
        Assert.Equal([1, 2], first.Items.Select(o => o.Id));
        Assert.Equal(3, first.Total);
        Assert.Equal(2, first.TotalPages);
        Assert.True(first.HasNextPage);
        Assert.False(first.HasPrevPage);
        var last = await Orders().ToPagedListAsync(2, 2, o => new { o.Label }, Token);
        Assert.Equal("three", Assert.Single(last.Items).Label);
        Assert.False(last.HasNextPage);
        Assert.True(last.HasPrevPage);
        Assert.Equal(3, last.Total);
        Assert.Equal("three", Assert.Single(Orders().ToPagedList(2, 2, o => o.Label).Items));
        var empty = await Orders().Where(o => o.Id < 0).ToPagedListAsync(1, 2, Token);
        Assert.Empty(empty.Items);
        Assert.Equal(0, empty.TotalPages);
        Assert.False(empty.HasNextPage);
        Assert.False(empty.HasPrevPage);
    }

    [Fact]
    public async Task PagingRejectsCancelledCallsAndRestoresPriorToken()
    {
        _db.Seed("Main");
        using var host = _db.CreateBuilder("Main").Build();
        await using var scope = host.Services.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var original = client.Ado.CancellationToken;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await client.Queryable<OrderRow>().OrderBy(o => o.Id).ToPagedListAsync(1, 1, cancel.Token);
        Assert.Equal(original, client.Ado.CancellationToken);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.Queryable<OrderRow>().ToPagedListAsync(1, 2, cancel.Token));
        Assert.Equal(original, client.Ado.CancellationToken);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, -1)]
    [InlineData(int.MaxValue, 3)]
    public async Task InvalidPagingArgumentsFailBeforeOpeningConnection(int page, int size)
    {
        using var host = _db.CreateBuilder("Main").Build();
        await using var scope = host.Services.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        Assert.Throws<ArgumentOutOfRangeException>(() => client.Queryable<OrderRow>().ToPagedList(page, size));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.Queryable<OrderRow>().ToPagedListAsync(page, size, Token));
        Assert.Throws<ArgumentOutOfRangeException>(() => Array.Empty<int>().ToPagedList(page, size));
        Assert.False(File.Exists(_db.FileName("Main")));
    }

    [Fact]
    public void InMemoryPageEnumeratesAStreamOnlyOnce()
    {
        var enumerations = 0;
        IEnumerable<int> Sequence()
        {
            enumerations++;
            for (var i = 1; i <= 5; i++)
            {
                yield return i;
            }
        }

        var result = Sequence().ToPagedList(3, 2);
        Assert.Equal(1, enumerations);
        Assert.Equal([5], result.Items);
        Assert.Equal(3, result.TotalPages);
        Assert.Equal(5, result.Total);
        Assert.Empty(new[] { 1, 2 }.ToPagedList(3, 1).Items);
    }

    public void Dispose() => _db.Dispose();
}
