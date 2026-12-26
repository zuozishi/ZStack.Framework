using Microsoft.Extensions.DependencyInjection;
using SqlSugar;

namespace ZStack.SqlSugar.Tests;

public sealed class RoutingTests : IDisposable
{
    private readonly DatabaseFixture _db = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task StartingAndReadingNeverCreateOrMutateAFilesystemDatabase()
    {
        _db.Seed("Main");
        var before = await File.ReadAllBytesAsync(_db.FileName("Main"), Token);
        using var host = _db.CreateBuilder("Main", "Absent").Build();
        await host.StartAsync(Token);
        await using var scope = host.Services.CreateAsyncScope();
        var sources = scope.ServiceProvider.GetRequiredService<ISqlSugarService>();
        Assert.Equal(3, await sources.Get().Queryable<OrderRow>().CountAsync(Token));
        Assert.Equal(before, await File.ReadAllBytesAsync(_db.FileName("Main"), Token));

        var missing = sources.Get("Absent");
        Assert.False(File.Exists(_db.FileName("Absent")));
        await Assert.ThrowsAsync<SqlSugarException>(() => missing.Ado.GetIntAsync("SELECT 1"));
        Assert.False(File.Exists(_db.FileName("Absent")));

        _db.Seed("Absent", "restored");
        Assert.Equal("restored", (await missing.Queryable<OrderRow>().FirstAsync(row => row.Id == 1, Token)).Label);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task TenantOnlyRepositoryDoesNotResolveMain()
    {
        _db.Seed("Tenant", "tenant");
        using var host = _db.CreateBuilder("Tenant").Build();
        await host.StartAsync(Token);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISqlSugarService>();
        Assert.False(service.Contains());
        Assert.False(service.TryGet(null, out _));
        Assert.Throws<KeyNotFoundException>(() => service.Get());

        var repository = scope.ServiceProvider.GetRequiredService<DbRepository<TenantOrder>>();
        Assert.Same(service.Get("Tenant"), repository.Context);
        Assert.Equal("tenant", (await repository.GetByIdAsync(1, Token)).Label);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task SystemTableAndUnmarkedRepositoryShareMainWhileTenantUsesNamedClient()
    {
        _db.Seed("Main", "system");
        _db.Seed("Tenant", "tenant");
        using var host = _db.CreateBuilder("Main", "Tenant").Build();
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var main = services.GetRequiredService<ISqlSugarClient>();
        var system = services.GetRequiredService<DbRepository<SystemOrder>>();
        var tenant = services.GetRequiredService<DbRepository<TenantOrder>>();
        Assert.Same(main, services.GetRequiredService<DbRepository<OrderRow>>().Context);
        Assert.Same(main, system.Context);
        Assert.NotSame(main, tenant.Context);
        Assert.Equal("system", (await system.GetByIdAsync(1, Token)).Label);
        Assert.Equal("tenant", (await tenant.GetByIdAsync(1, Token)).Label);
    }

    [Fact]
    public async Task ParallelFirstUsePublishesOnlyOneCompleteClientPerScopeAndSource()
    {
        var calls = 0;
        var builder = _db.CreateBuilder("Main", "Tenant");
        builder.Services.Configure<DbConnectionOptions>(options => options.ConfigureClient = _ =>
            Interlocked.Increment(ref calls));
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISqlSugarService>();
        Assert.True(service.Contains("Tenant"));
        Assert.Equal(0, calls);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = Enumerable.Range(0, 32).Select(async i =>
        {
            await gate.Task;
            return i % 2 == 0 ? service.Get("Tenant") : service.Get();
        }).ToArray();

        gate.SetResult();
        var clients = await Task.WhenAll(requests);
        Assert.Equal(2, calls);
        Assert.All(clients, (client, index) => Assert.Same(clients[index % 2], client));
        Assert.NotSame(clients[0], clients[1]);
        Assert.All(clients, client => Assert.Equal(17, client.Ado.CommandTimeOut));
    }

    [Fact]
    public async Task FailedClientSetupIsDisposedAndRetriedWithoutAffectingOtherSources()
    {
        _db.Seed("Tenant");
        var builder = _db.CreateBuilder("Main", "Tenant");
        var attempts = 0;
        System.Data.IDbConnection? failed = null;
        builder.Services.Configure<DbConnectionOptions>(options => options.ConfigureClient = client =>
        {
            if (client.CurrentConnectionConfig.ConfigId.ToString() == "Tenant" &&
                Interlocked.Increment(ref attempts) == 1)
            {
                client.Open();
                failed = client.Ado.Connection;
                throw new InvalidOperationException("initialization failed");
            }
        });

        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISqlSugarService>();
        var main = service.Get();
        Assert.Throws<InvalidOperationException>(() => service.TryGet("Tenant", out _));
        Assert.Equal(System.Data.ConnectionState.Closed, failed!.State);
        var recovered = service.Get("Tenant");
        Assert.Equal(3, await recovered.Queryable<OrderRow>().CountAsync(Token));
        Assert.Same(recovered, service.Get("Tenant"));
        Assert.Same(main, service.Get());
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task DifferentScopesAndHostsNeverShareClientsOrTransactions()
    {
        using var other = new DatabaseFixture();
        _db.Seed("Main", "first");
        other.Seed("Main", "second");
        using var hostA = _db.CreateBuilder("Main").Build();
        using var hostB = other.CreateBuilder("Main").Build();
        await using var a = hostA.Services.CreateAsyncScope();
        await using var b = hostB.Services.CreateAsyncScope();
        var clientA = a.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var clientB = b.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var markers = await Task.WhenAll(
            clientA.Queryable<OrderRow>().FirstAsync(x => x.Id == 1, Token),
            clientB.Queryable<OrderRow>().FirstAsync(x => x.Id == 1, Token));
        Assert.Equal("first", markers[0].Label);
        Assert.Equal("second", markers[1].Label);
        Assert.NotSame(clientA, clientB);

        System.Data.IDbConnection connection;
        await using (var second = hostA.Services.CreateAsyncScope())
        {
            var client = second.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            Assert.NotSame(clientA, client);
            await client.Ado.BeginTranAsync();
            connection = client.Ado.Connection;
            await client.Ado.ExecuteCommandAsync("INSERT INTO orders VALUES (4, 'not-committed')");
            Assert.Null(clientA.Ado.Transaction);
            Assert.Null(clientB.Ado.Transaction);
        }

        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
        Assert.Equal(3, await clientA.Queryable<OrderRow>().CountAsync(Token));
    }

    [Fact]
    public async Task UnderlineConventionsAreLocalAndNeverReplaceExplicitNames()
    {
        var builder = _db.CreateBuilder("Main", "Tenant");
        builder.Configuration["DbConnection:ConnectionConfigs:0:DbSettings:EnableUnderLine"] = "true";
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISqlSugarService>();
        var mapped = service.Get().EntityMaintenance.GetEntityInfo<InvoiceLine>();
        var original = service.Get("Tenant").EntityMaintenance.GetEntityInfo<InvoiceLine>();
        Assert.Equal("invoice_line", mapped.DbTableName);
        Assert.Equal("InvoiceLine", original.DbTableName);
        Assert.Contains(mapped.Columns, c => c.DbColumnName == "line_number");
        Assert.Contains(original.Columns, c => c.DbColumnName == "LineNumber");
        Assert.Contains(mapped.Columns, c => c.DbColumnName == "ExactValue");
        Assert.Equal("orders", service.Get().EntityMaintenance.GetEntityInfo<OrderRow>().DbTableName);
    }

    public void Dispose() => _db.Dispose();

    [SugarTable("orders"), Tenant("Tenant")]
    public class TenantOrder
    {
        [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
        public int Id { get; set; }

        [SugarColumn(ColumnName = "label")]
        public string Label { get; set; } = "";
    }

    [SysTable, Tenant("Tenant"), SugarTable("orders")]
    public sealed class SystemOrder : TenantOrder;

    [SugarTable]
    public sealed class InvoiceLine
    {
        [SugarColumn]
        public int LineNumber { get; set; }

        [SugarColumn(ColumnName = "ExactValue")]
        public int LineAmount { get; set; }
    }
}
