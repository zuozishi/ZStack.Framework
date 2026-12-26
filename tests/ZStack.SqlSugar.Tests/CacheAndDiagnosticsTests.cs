using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SqlSugar;

namespace ZStack.SqlSugar.Tests;

public sealed class CacheAndDiagnosticsTests : IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly DatabaseFixture _db = new();

    private static ICacheService QueryCache(ISqlSugarClient client) =>
        client.CurrentConnectionConfig.ConfigureExternalServices.DataInfoCacheService;

    [Fact]
    public async Task CacheHandlesMissHitExpirationAndRemovalWithoutRecursion()
    {
        using var host = _db.CreateBuilder("Main").Build();
        await using var scope = host.Services.CreateAsyncScope();
        var cache = QueryCache(scope.ServiceProvider.GetRequiredService<ISqlSugarClient>());
        Assert.Null(cache.Get<string>("first"));
        Assert.False(cache.ContainsKey<string>("first"));
        cache.Add("first", "one");
        Assert.Equal("one", cache.Get<string>("first"));
        Assert.Equal("one", cache.GetOrCreate("first", () => "changed"));
        Assert.Equal("two", cache.GetOrCreate("second", () => "two", 1));
        Assert.Contains("first", cache.GetAllKey<string>());
        cache.Remove<string>("first");
        Assert.Null(cache.Get<string>("first"));
        await Task.Delay(TimeSpan.FromMilliseconds(1100), Token);
        Assert.False(cache.ContainsKey<string>("second"));
        Assert.Empty(cache.GetAllKey<string>());
    }

    [Fact]
    public async Task CacheIsSharedAcrossScopesOnlyForTheSameHostAndSource()
    {
        using var host = _db.CreateBuilder("Main", "Tenant").Build();
        using var other = _db.CreateBuilder("Main").Build();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 12).Select(async i =>
        {
            await using var scope = host.Services.CreateAsyncScope();
            await gate.Task;
            var client = scope.ServiceProvider.GetRequiredService<ISqlSugarService>().Get("Tenant");
            QueryCache(client).Add($"item-{i}", i);
            return client.ContextID;
        }).ToArray();
        gate.SetResult();
        Assert.Equal(tasks.Length, (await Task.WhenAll(tasks)).Distinct().Count());

        await using var first = host.Services.CreateAsyncScope();
        var sources = first.ServiceProvider.GetRequiredService<ISqlSugarService>();
        Assert.Equal(tasks.Length, QueryCache(sources.Get("Tenant")).GetAllKey<int>().Count());
        Assert.Empty(QueryCache(sources.Get()).GetAllKey<int>());
        QueryCache(sources.Get()).Add("only-a", "value");
        await using var second = other.Services.CreateAsyncScope();
        Assert.Null(QueryCache(second.ServiceProvider.GetRequiredService<ISqlSugarClient>()).Get<string>("only-a"));
    }

    [Fact]
    public async Task SqlSugarUsesCacheOnlyForExplicitlyCachedQueries()
    {
        _db.Seed("Main");
        using var host = _db.CreateBuilder("Main").Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var cache = QueryCache(db);
        Assert.Equal(3, await db.Queryable<OrderRow>().CountAsync(Token));
        Assert.Empty(cache.GetAllKey<object>());
        var initial = await db.Queryable<OrderRow>().OrderBy(o => o.Id).WithCache(60).ToListAsync(Token);
        Assert.NotEmpty(cache.GetAllKey<object>());
        await db.Ado.ExecuteCommandAsync("UPDATE orders SET label='changed' WHERE id=1");
        var cached = await db.Queryable<OrderRow>().OrderBy(o => o.Id).WithCache(60).ToListAsync(Token);
        Assert.Equal("ready", initial[0].Label);
        Assert.Equal("ready", cached[0].Label);
        Assert.Equal("changed", (await db.Queryable<OrderRow>().FirstAsync(o => o.Id == 1, Token)).Label);
    }

    [Fact]
    public async Task TransactionDoesNotReadStaleCacheOrPublishUncommittedResults()
    {
        _db.Seed("Main");
        using var host = _db.CreateBuilder("Main").Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        Task<List<OrderRow>> Read(int id) => db.Queryable<OrderRow>()
            .Where(o => o.Id == id).WithCache(60).ToListAsync(Token);

        Assert.Equal("ready", Assert.Single(await Read(1)).Label);
        await db.Ado.BeginTranAsync();
        try
        {
            await db.Ado.ExecuteCommandAsync("UPDATE orders SET label='uncommitted'");
            Assert.Equal("uncommitted", Assert.Single(await Read(1)).Label);
            Assert.Equal("uncommitted", Assert.Single(await Read(2)).Label);
        }
        finally
        {
            await db.Ado.RollbackTranAsync();
        }

        Assert.Equal("two", Assert.Single(await Read(2)).Label);
    }

    [Fact]
    public async Task EachCommandFinishesOneSpanAndEmitsOnlySafeDiagnosticFields()
    {
        const string id = "audit-probe";
        const string privateValue = "synthetic-private-value";
        _db.Seed(id);
        var builder = _db.CreateBuilder(id);
        var logs = new LogCollector();
        builder.Logging.SetMinimumLevel(LogLevel.Debug).AddProvider(logs);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarService>().Get(id);
        var finished = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "SqlSugar",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.GetTagItem("db.namespace") as string == id)
                {
                    finished.Enqueue(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        using var parent = new Activity("sample").Start();
        Assert.Equal(0, await db.Queryable<OrderRow>().Where(o => o.Label == privateValue).CountAsync(Token));
        Assert.Same(parent, Activity.Current);
        await Assert.ThrowsAsync<SqliteException>(() =>
            db.Ado.GetIntAsync($"SELECT '{privateValue}' FROM missing_table"));
        Assert.Same(parent, Activity.Current);
        Assert.Equal(1, await db.Ado.GetIntAsync("SELECT 1"));
        Assert.Same(parent, Activity.Current);
        Assert.Equal([ActivityStatusCode.Ok, ActivityStatusCode.Error, ActivityStatusCode.Ok],
            finished.Select(activity => activity.Status));
        Assert.All(finished, activity =>
        {
            Assert.Equal(parent.SpanId, activity.ParentSpanId);
            Assert.Equal(ActivityKind.Client, activity.Kind);
            Assert.NotNull(activity.GetTagItem("db.operation.name"));
            Assert.Empty(activity.Events);
        });
        Assert.Equal(3, logs.Entries.Count(line => line.Contains("ZStack.SqlSugar.Command")));
        var captured = string.Join("\n", logs.Entries.Concat(finished.Select(
            activity => activity.DisplayName + string.Join(",", activity.TagObjects))));
        Assert.DoesNotContain(privateValue, captured);
        Assert.DoesNotContain(_db.FileName(id), captured);
        Assert.DoesNotContain("missing_table", captured);
        Assert.DoesNotContain("SELECT ", captured, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => _db.Dispose();

    private sealed class LogCollector : ILoggerProvider
    {
        public ConcurrentQueue<string> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Writer(categoryName, Entries);
        public void Dispose() { }

        private sealed class Writer(string category, ConcurrentQueue<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
                Func<TState, Exception?, string> formatter) =>
                entries.Enqueue($"{category} {formatter(state, error)} {error}");
        }
    }
}
