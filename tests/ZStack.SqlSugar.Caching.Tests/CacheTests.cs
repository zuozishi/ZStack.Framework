using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using ZStack.Caching;
using ZStack.Caching.Redis;

namespace ZStack.SqlSugar.Caching.Tests;

public sealed class CacheTests : IDisposable
{
    private const string RedisPort = "ZSTACK_TEST_CACHE_REDIS_PORT";
    private const string DefaultScope = "private-scope";
    private const string Tenant = "private-source";
    private const string Parameter = "private-filter";
    private const string Tag = "private-tag";
    private readonly string _prefix = $"tests-query-{Guid.NewGuid():N}";
    private readonly SqliteConnection _anchor = new($"Data Source=db-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public CacheTests()
    {
        _anchor.Open();
        using var command = _anchor.CreateCommand();
        command.CommandText = """
            CREATE TABLE orders (id INTEGER PRIMARY KEY, label TEXT);
            INSERT INTO orders VALUES (1, 'first'), (2, 'second');
            """;
        command.ExecuteNonQuery();
    }

    public static TheoryData<string> Backends()
    {
        var cases = new TheoryData<string> { "memory" };
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RedisPort)))
        {
            cases.Add("redis");
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task WithCacheStoresSnapshotsAcrossScopesWithoutExposingTheQuery(string backend)
    {
        using var host = Host(backend);
        var cache = host.GetRequiredService<IZStackCache>();
        using (var first = host.CreateScope())
        {
            var db = Client(first, Tenant);
            Assert.Equal(2, await db.Queryable<Row>().CountAsync(Token));
            Assert.Empty(await cache.SearchKeysAsync("*", cancellationToken: Token));

            var initial = Assert.Single(await Query(db, 1).ToListAsync(Token));
            initial.Label = "modified";
            await db.Ado.ExecuteCommandAsync("UPDATE orders SET label='changed' WHERE id=1");
        }

        using var second = host.CreateScope();
        var source = Client(second, Tenant);
        Assert.Equal("first", Assert.Single(Query(source, 1).ToList()).Label);
        Assert.Equal("second", Assert.Single(await Query(source, 2).ToListAsync(Token)).Label);
        Assert.Equal("changed", Assert.Single(await Query(Client(second), 1).ToListAsync(Token)).Label);
        Assert.Equal("changed", (await source.Queryable<Row>().FirstAsync(x => x.Id == 1, Token)).Label);

        var raw = await source.SqlQueryable<Row>("SELECT 3 AS id, 'private-literal' AS label")
            .WithCache(60).ToListAsync(Token);
        Assert.Equal("private-literal", Assert.Single(raw).Label);
        source.DataCache.Add("SqlSugarDataCache.private.[orders]", 42, 60);
        Data(source).GetOrCreate("SqlSugarDataCache.private.[orders]", () => 42, 60);
        var keys = await cache.SearchKeysAsync("*", cancellationToken: Token);
        Assert.NotEmpty(keys);
        var sourceName = new SqliteConnectionStringBuilder(_anchor.ConnectionString).DataSource;
        foreach (var secret in new[] { DefaultScope, Tenant, Parameter, Tag, sourceName, "private", "SELECT", "WHERE", "label", "@" })
        {
            Assert.DoesNotContain(secret, string.Join(" ", keys), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task LocalTransactionBypassesCacheAndCommitNeedsExplicitInvalidation(string backend)
    {
        using var host = Host(backend);
        using var scope = host.CreateScope();
        var db = Client(scope);
        var other = Client(scope, Tenant);
        var data = Data(db);
        var cache = host.GetRequiredService<IZStackCache>();
        await cache.SetAsync("unrelated", 42, cancellationToken: Token);
        Assert.Equal("first", Assert.Single(Query(db, 1).ToList()).Label);
        Assert.Equal("first", Assert.Single(Query(other, 1).ToList()).Label);
        data.Add("probe", 1);

        await db.Ado.BeginTranAsync();
        try
        {
            await db.Ado.ExecuteCommandAsync("UPDATE orders SET label='pending'");
            Assert.Equal("pending", Assert.Single(await Query(db, 1).ToListAsync(Token)).Label);
            Assert.Equal("pending", Assert.Single(await Query(db, 2).ToListAsync(Token)).Label);
            Assert.Empty(data.GetAllKey<object>());
            Assert.False(data.ContainsKey<int>("probe"));
            Assert.Equal(0, data.Get<int>("probe"));
            data.Add("probe", 2);
            data.Remove<int>("probe");
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.InvalidateQueryCacheAsync(Token));
        }
        finally
        {
            await db.Ado.RollbackTranAsync();
        }

        Assert.Equal(1, data.Get<int>("probe"));
        Assert.Equal("second", Assert.Single(Query(db, 2).ToList()).Label);
        await db.ExecuteInTransactionAsync(async (client, _) =>
        {
            await client.Ado.ExecuteCommandAsync("UPDATE orders SET label='committed'");
        }, Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            db.InvalidateQueryCacheAsync(new CancellationToken(true)));
        Assert.Equal("first", Assert.Single(Query(db, 1).ToList()).Label);
        await db.InvalidateQueryCacheAsync(Token);
        Assert.Empty(data.GetAllKey<object>());
        Assert.Equal("committed", Assert.Single(await Query(db, 1).ToListAsync(Token)).Label);
        Assert.Equal("first", Assert.Single(Query(other, 1).ToList()).Label);
        Assert.Equal(42, (await cache.GetAsync<int>("unrelated", Token)).Value);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task OnlyMatchingRedisHostsShareResultsAndInvalidation(string backend)
    {
        using var first = Host(backend);
        using var second = Host(backend);
        using var isolated = Host(backend, "different-contract");
        using var a = first.CreateScope();
        using var b = second.CreateScope();
        using var c = isolated.CreateScope();
        var original = Client(a);
        var peer = Client(b);
        Assert.Equal("first", Assert.Single(Query(original, 1).ToList()).Label);
        await original.Ado.ExecuteCommandAsync("UPDATE orders SET label='new'");
        Assert.Equal(backend == "redis" ? "first" : "new", Assert.Single(Query(peer, 1).ToList()).Label);
        Assert.Equal("new", Assert.Single(Query(Client(c), 1).ToList()).Label);
        await peer.InvalidateQueryCacheAsync(Token);
        Assert.Equal(backend == "redis" ? "new" : "first", Assert.Single(Query(original, 1).ToList()).Label);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task NativeTableRemovalMatchesSanitizedKeysAndPreservesOtherEntries(string backend)
    {
        using var host = Host(backend);
        using var scope = host.CreateScope();
        var db = Client(scope);
        var data = Data(db);
        Assert.Equal("first", Assert.Single(await Query(db, 1).ToListAsync(Token)).Label);
        var key = Assert.Single(db.DataCache.GetAllKey());
        Assert.Contains(".orders.", key);
        Assert.True(data.ContainsKey<string>(key));
        db.DataCache.Add("manual", "other", 60);
        Assert.Equal("other", db.DataCache.Get<string>("manual"));
        await db.Updateable<Row>().SetColumns(o => o.Label == "new").Where(o => o.Id == 1)
            .RemoveDataCache().ExecuteCommandAsync(Token);
        Assert.False(data.ContainsKey<string>(key));
        Assert.Equal("new", Assert.Single(Query(db, 1).ToList()).Label);
        Assert.Equal("other", db.DataCache.Get<string>("manual"));
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task LateLoadCannotRepublishOldDataAfterInvalidation(string backend)
    {
        using var host = Host(backend);
        using var reader = host.CreateScope();
        using var writer = host.CreateScope();
        var old = Client(reader);
        var current = Client(writer);
        using var resume = new ManualResetEventSlim();
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = Task.Run(() => Data(old).GetOrCreate("slow", () =>
        {
            var row = old.Queryable<Row>().First(o => o.Id == 1);
            loading.SetResult();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(15), Token));
            return row.Label;
        }, 60), Token);

        try
        {
            await loading.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            await current.Ado.ExecuteCommandAsync("UPDATE orders SET label='fresh' WHERE id=1");
            await current.InvalidateQueryCacheAsync(Token);
            Assert.Equal("fresh", Data(current).GetOrCreate("slow", () =>
                current.Queryable<Row>().First(o => o.Id == 1).Label, 60));
        }
        finally
        {
            resume.Set();
        }

        Assert.Equal("first", await delayed);
        Assert.Equal("fresh", Data(current).Get<string>("slow"));
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task QueryLifetimeOverridesBackendAndNonpositiveLifetimeBypassesIt(string backend)
    {
        using var host = Host(backend);
        using var scope = host.CreateScope();
        var db = Client(scope);
        var cache = host.GetRequiredService<IZStackCache>();
        var data = Data(db);
        Assert.Equal(2, db.Queryable<Row>().WithCache().Count());
        var count = await cache.GetAsync<JsonElement>(Assert.Single(data.GetAllKey<object>()), Token);
        Assert.InRange(count.TimeToLive!.Value.TotalSeconds, 1, 30);
        Assert.Equal("first", Assert.Single(Query(db, 1, 1).ToList()).Label);
        await db.Ado.ExecuteCommandAsync("UPDATE orders SET label='fresh'");
        Assert.Equal("fresh", Assert.Single(Query(db, 1, 0).ToList()).Label);
        Assert.Equal("first", Assert.Single(Query(db, 1, 1).ToList()).Label);
        await Task.Delay(TimeSpan.FromMilliseconds(1150), Token);
        Assert.Equal("fresh", Assert.Single(Query(db, 1, 1).ToList()).Label);

        data.Add("manual", 42);
        data.Add("manual", 99, -1);
        Assert.False(data.ContainsKey<int>("manual"));
        Assert.Null(data.GetOrCreate<string?>("null", () => null));
        Assert.True(data.ContainsKey<string?>("null"));
        Assert.Null(data.GetOrCreate<string?>("null", () => "replacement"));
        Assert.Throws<ArgumentOutOfRangeException>(() => data.Add("manual", 42, 365 * 86400 + 1));
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task SynchronousCacheDoesNotCaptureTheWaitingContextOrWrapErrors(string backend)
    {
        using var host = Host(backend);
        using var scope = host.CreateScope();
        var db = Client(scope);
        var cache = Data(db);
        await Task.Run(() =>
        {
            var previous = SynchronizationContext.Current;
            var caller = new SynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(caller);
            try
            {
                var error = Assert.Throws<InvalidOperationException>(() => cache.GetOrCreate<int>("failed", () =>
                {
                    Assert.NotSame(caller, SynchronizationContext.Current);
                    throw new InvalidOperationException("factory");
                }));
                Assert.Equal("factory", error.Message);
                Assert.False(cache.ContainsKey<int>("failed"));
                Assert.Equal(7, cache.GetOrCreate("failed", () => 7));
                Assert.Equal("first", Assert.Single(Query(db, 1).ToList()).Label);
                Assert.Same(caller, SynchronizationContext.Current);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }, Token).WaitAsync(TimeSpan.FromSeconds(15), Token);
    }

    [Fact]
    public async Task ExistingClientConfigurationAndLocalMetadataArePreserved()
    {
        var services = Services().AddZStackMemoryCache().AddZStackSqlSugarQueryCache(DefaultScope);
        services.Configure<DbConnectionOptions>(o => o.ConfigureClient = db => db.Ado.CommandTimeOut = 13);
        using var host = services.BuildServiceProvider();
        using var first = host.CreateScope();
        using var other = host.CreateScope();
        var db = Client(first);
        Assert.Equal(13, db.Ado.CommandTimeOut);
        const string key = "reflection";
        Metadata(db).Add<Func<int>>(key, () => 7);
        Assert.Equal(7, Metadata(Client(other)).Get<Func<int>>(key)());
        Assert.Null(Metadata(Client(first, Tenant)).Get<Func<int>>(key));
        Assert.Empty(await host.GetRequiredService<IZStackCache>().SearchKeysAsync("*", cancellationToken: Token));
    }

    [Fact]
    public async Task DisabledAdapterLeavesSqlSugarLocalAndDoesNotUseTheConfiguredBackend()
    {
        using var host = Services().AddZStackMemoryCache().BuildServiceProvider();
        using var scope = host.CreateScope();
        var db = Client(scope);
        Assert.Single(Query(db, 1).ToList());
        Assert.Single(Data(db).GetAllKey<string>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.InvalidateQueryCacheAsync(Token));
        Assert.Empty(await host.GetRequiredService<IZStackCache>().SearchKeysAsync("*", cancellationToken: Token));
    }

    [Fact]
    public async Task OldAdoCancellationTokenDoesNotCancelTheNextSynchronousCacheLookup()
    {
        using var host = Host("memory");
        using var scope = host.CreateScope();
        var db = Client(scope);
        using var previous = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Assert.Single(await Query(db, 1).ToListAsync(previous.Token));
        previous.Cancel();
        Assert.Single(Query(db, 1).ToList());
        Assert.Single(Query(db, 2).ToList());
    }

    [Fact]
    public void ScopeAndRegistrationAreExplicit()
    {
        var services = Services();
        foreach (var value in new[] { "", " ", " trailing ", "a\0b", new string('x', 129) })
        {
            Assert.Throws<ArgumentException>(() => services.AddZStackSqlSugarQueryCache(value));
        }
        services.AddZStackSqlSugarQueryCache(DefaultScope);
        Assert.Throws<InvalidOperationException>(() => services.AddZStackSqlSugarQueryCache("other"));
        using var host = services.BuildServiceProvider();
        using var scope = host.CreateScope();
        Assert.Throws<InvalidOperationException>(() => Client(scope));
    }

    private static ISugarQueryable<Row> Query(ISqlSugarClient db, int id, int seconds = 60) =>
        db.Queryable<Row>().Where(o => o.Id == id && o.Label != Parameter).WithCache(Tag, seconds);

    private static ICacheService Data(ISqlSugarClient db) =>
        db.CurrentConnectionConfig.ConfigureExternalServices.DataInfoCacheService;

    private static ICacheService Metadata(ISqlSugarClient db) =>
        db.CurrentConnectionConfig.ConfigureExternalServices.ReflectionInoCacheService;

    private static ISqlSugarClient Client(IServiceScope scope, string? id = null) =>
        scope.ServiceProvider.GetRequiredService<ISqlSugarService>().Get(id);

    private IServiceCollection Services()
    {
        var section = new ConfigurationManager().GetSection("DbConnection");
        foreach (var item in new[] { (0, "Main"), (1, Tenant) })
        {
            var source = section.GetSection($"ConnectionConfigs:{item.Item1}");
            source["ConfigId"] = item.Item2;
            source["DbType"] = "Sqlite";
            source["ConnectionString"] = _anchor.ConnectionString;
        }
        return new ServiceCollection().AddZStackSqlSugar(section);
    }

    private ServiceProvider Host(string backend, string scope = DefaultScope)
    {
        var services = Services();
        void Configure(CacheOptions options)
        {
            options.Prefix = _prefix;
            options.LifetimeSeconds = 30;
        }

        if (backend == "memory")
        {
            services.AddZStackMemoryCache(configure: Configure);
        }
        else
        {
            if (!ushort.TryParse(Environment.GetEnvironmentVariable(RedisPort), out var port) || port == 0)
            {
                throw new InvalidOperationException("请指定本机专用 Redis 的端口。");
            }
            services.AddZStackRedisCache($"127.0.0.1:{port},defaultDatabase=11,connectTimeout=3000,connectRetry=1",
                configure: Configure);
        }
        return services.AddZStackSqlSugarQueryCache(scope).BuildServiceProvider(validateScopes: true);
    }

    public void Dispose() => _anchor.Dispose();

    [SugarTable("orders")]
    public sealed class Row
    {
        [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
        public int Id { get; set; }

        [SugarColumn(ColumnName = "label")]
        public string Label { get; set; } = "";
    }
}
