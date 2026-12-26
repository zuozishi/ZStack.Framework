using Microsoft.Extensions.DependencyInjection;
using SqlSugar;

namespace ZStack.SqlSugar.IntegrationTests;

public sealed class SqlSugarRuntimeTests(RuntimeDatabase fixture) : IClassFixture<RuntimeDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MainAndTenantUseDifferentPhysicalDatabasesAndRespectSystemTables()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var scoped = scope.ServiceProvider;
        var db = scoped.GetRequiredService<ISqlSugarService>();
        var sales = scoped.GetRequiredService<DbRepository<Order>>();
        var main = scoped.GetRequiredService<DbRepository<SystemOrder>>();
        Assert.Same(db.Get("Main"), scoped.GetRequiredService<ISqlSugarClient>());
        Assert.Equal("Sales", (await sales.GetByIdAsync(1L, Token)).Label);
        Assert.Equal("Main", (await main.GetByIdAsync(1L, Token)).Label);
        Assert.Equal("Main", (await db.Get("Main").Queryable<Order>().Where(o => o.Id == 1).FirstAsync(Token)).Label);
    }

    [Fact]
    public async Task GeneratedIdAuditAndScaleSurviveObjectInsertAndUpdate()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var sales = scope.ServiceProvider.GetRequiredService<DbRepository<Order>>();
        var before = DateTime.UtcNow.AddSeconds(-1);
        var row = new Order { Label = "first", Amount = 12345678.9012m };
        Assert.True(await sales.InsertAsync(row, Token));
        Assert.True(row.Id > 0);
        var saved = await sales.GetByIdAsync(row.Id, Token);
        if (fixture.Engine == "Sqlite")
        {
            // SQLite 的 NUMERIC 列可能以二进制浮点存储，按业务声明的四位小数核验。
            Assert.Equal(12345678.9012m, saved.Amount, 4);
        }
        else
        {
            Assert.Equal(12345678.9012m, saved.Amount);
        }
        Assert.Equal("Sales", saved.AuditedBy);
        Assert.InRange(saved.CreatedUtc!.Value, before, DateTime.UtcNow.AddSeconds(1));
        Assert.NotNull(saved.UpdatedUtc);
        var created = saved.CreatedUtc;
        saved.Label = "second";
        saved.CreatedUtc = DateTime.UnixEpoch;
        saved.UpdatedUtc = DateTime.UnixEpoch;
        saved.AuditedBy = null;
        Assert.True(await sales.UpdateAsync(saved, Token));
        var updated = await sales.GetByIdAsync(row.Id, Token);
        Assert.Equal(created, updated.CreatedUtc);
        Assert.InRange(updated.UpdatedUtc!.Value, before, DateTime.UtcNow.AddSeconds(1));
        Assert.Equal("Sales", updated.AuditedBy);
        Assert.Equal("second", updated.Label);
    }

    [Fact]
    public async Task RepositorySharesCommitAndRollbackWithTheNamedClient()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarService>().Get("Sales");
        var repository = scope.ServiceProvider.GetRequiredService<DbRepository<Order>>();
        var row = new Order { Id = 11, Label = "committed", Amount = 10.5m };
        await db.ExecuteInTransactionAsync(async (_, ct) =>
        {
            Assert.True(await repository.InsertAsync(row, ct));
        }, Token);
        Assert.Equal(11, row.Id);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.ExecuteInTransactionAsync(async (client, ct) =>
            {
                Assert.Equal(1, await client.Deleteable<Order>().Where(o => o.Id == 11).ExecuteCommandAsync(ct));
                Assert.Null(await repository.GetByIdAsync(11L, ct));
                throw new InvalidOperationException("rollback");
            }, Token));
        Assert.Equal("rollback", failure.Message);
        Assert.Equal("committed", (await repository.GetByIdAsync(11L, Token)).Label);
    }

    [Fact]
    public async Task CancellationAfterWriteRollsBackAndReleasesTheTransaction()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarService>().Get("Sales");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.ExecuteInTransactionAsync(async (client, ct) =>
        {
            var row = new Order { Id = 12, Label = "cancelled" };
            Assert.Equal(1, await client.Insertable(row).ExecuteCommandAsync(ct));
            await stop.CancelAsync();
        }, stop.Token));
        Assert.Null(db.Ado.Transaction);
        Assert.False(await db.Queryable<Order>().AnyAsync(o => o.Id == 12, Token));
    }

    [Fact]
    public async Task StablePaginationProjectsAndReturnsTheLastPage()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        foreach (var id in new[] { 23, 21, 22 })
        {
            var row = new Order { Id = id, Label = $"page-{id}" };
            Assert.Equal(1, await db.Insertable(row).ExecuteCommandAsync(Token));
        }

        var page = await db.Queryable<Order>().Where(o => o.Id >= 21 && o.Id <= 23).OrderBy(o => o.Id)
            .ToPagedListAsync(2, 2, o => new { o.Id, o.Label }, Token);
        Assert.Equal(3, page.Total);
        Assert.Equal(2, page.TotalPages);
        Assert.Equal("page-23", Assert.Single(page.Items).Label);
        Assert.False(page.HasNextPage);
    }
}

[SugarTable("zstack_it_orders"), Tenant("Sales")]
public sealed class Order
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public long Id { get; set; }
    [SugarColumn(ColumnName = "label")]
    public string Label { get; set; } = "";
    [SugarColumn(ColumnName = "amount", Length = 18, DecimalDigits = 4)]
    public decimal Amount { get; set; }
    [SugarColumn(ColumnName = "created_utc", IsNullable = true)]
    public DateTime? CreatedUtc { get; set; }
    [SugarColumn(ColumnName = "updated_utc", IsNullable = true)]
    public DateTime? UpdatedUtc { get; set; }
    [SugarColumn(ColumnName = "audited_by", IsNullable = true)]
    public string? AuditedBy { get; set; }
}

[SugarTable("zstack_it_orders"), SysTable, Tenant("Sales")]
public sealed class SystemOrder
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public long Id { get; set; }
    [SugarColumn(ColumnName = "label")]
    public string Label { get; set; } = "";
}
