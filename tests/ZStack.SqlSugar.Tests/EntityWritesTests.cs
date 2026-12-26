using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SqlSugar;

namespace ZStack.SqlSugar.Tests;

public sealed class EntityWritesTests : IDisposable
{
    private readonly DatabaseFixture _db = new();
    private static readonly DateTimeOffset First = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [Fact]
    public void WithoutOptInNoPrimaryKeysOrTimestampsAreFilled()
    {
        using var host = Build(false);
        using var scope = host.Services.CreateScope();
        var db = Open(scope);
        var order = new WriteOrder { Label = "unchanged" };
        db.Insertable(order).ExecuteCommand();
        Assert.Equal(0, order.Id);
        Assert.Null(order.CreatedAt);
        Assert.Null(order.UpdatedAt);
        Assert.Null(db.Queryable<WriteOrder>().First().CreatedAt);
    }

    [Fact]
    public void LongKeyAndAuditAreResolvedInEachClientScope()
    {
        var builder = CreateBuilder();
        builder.Services.AddScoped<Actor>();
        builder.Services.AddScoped<SqlSugarLongIdGenerator>(sp =>
        {
            var actor = sp.GetRequiredService<Actor>();
            return source =>
            {
                actor.Keys.Add(source);
                return actor.Id;
            };
        });
        builder.Services.AddScoped<SqlSugarEntityAudit>(sp =>
        {
            var actor = sp.GetRequiredService<Actor>();
            return (source, _, field) =>
            {
                actor.Fields.Add((source, field.PropertyName));
                if (field.PropertyName == nameof(WriteOrder.Writer))
                {
                    field.SetValue(actor.Id);
                }
            };
        });

        using var host = builder.Build();
        using (var first = host.Services.CreateScope())
        {
            var db = Open(first);
            var actor = first.ServiceProvider.GetRequiredService<Actor>();
            actor.Id = 101;
            var order = new WriteOrder { Label = "first" };
            db.Insertable(order).ExecuteCommand();
            Assert.Equal(101, order.Id);
            Assert.Equal(101, order.Writer);
            Assert.Equal("Main", Assert.Single(actor.Keys));
            Assert.Equal(["Label", "Writer"], actor.Fields.Select(f => f.Property).Order());
            Assert.All(actor.Fields, f => Assert.Equal("Main", f.Source));
        }

        using (var second = host.Services.CreateScope())
        {
            var db = second.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var actor = second.ServiceProvider.GetRequiredService<Actor>();
            actor.Id = 202;
            db.Updateable(new WriteOrder { Id = 101, Label = "changed" }).ExecuteCommand();
            Assert.Empty(actor.Keys);
            Assert.Equal(202, db.Queryable<WriteOrder>().First().Writer);
            var order = new WriteOrder { Label = "second" };
            db.Insertable(order).ExecuteCommand();
            Assert.Equal(202, order.Id);
            Assert.Equal("Main", Assert.Single(actor.Keys));
        }
    }

    [Fact]
    public void ObjectInsertAndUpdateRespectExistingValuesAndProtectCreationTime()
    {
        var clock = new Clock { Now = First };
        var builder = CreateBuilder();
        builder.Services.AddSingleton<TimeProvider>(clock);
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var db = Open(scope);
        var order = new WriteOrder { Id = 10, Label = "first" };
        db.Insertable(order).ExecuteCommand();
        Assert.Equal(First.UtcDateTime, order.CreatedAt);
        Assert.Equal(DateTimeKind.Utc, order.CreatedAt!.Value.Kind);
        Assert.Equal(First, order.UpdatedAt);

        var supplied = new WriteOrder
        {
            Id = 11,
            Label = "prior",
            CreatedAt = First.AddDays(-2).UtcDateTime,
            UpdatedAt = First.AddDays(-1)
        };
        db.Insertable(supplied).ExecuteCommand();
        Assert.Equal(First.AddDays(-2).UtcDateTime, supplied.CreatedAt);
        Assert.Equal(First.AddDays(-1), supplied.UpdatedAt);

        var before = db.Ado.GetString("SELECT updated_at FROM write_order WHERE id=10");
        clock.Now = First.AddDays(1);
        var detached = new WriteOrder { Id = 10, Label = "second", UpdatedAt = First };
        db.Updateable(detached).ExecuteCommand();
        Assert.Null(detached.CreatedAt);
        Assert.Equal(clock.Now, detached.UpdatedAt);
        var saved = db.Queryable<WriteOrder>().First(row => row.Id == 10);
        Assert.Equal(First.UtcDateTime, saved.CreatedAt);
        Assert.Equal("second", saved.Label);
        Assert.NotEqual(before, db.Ado.GetString("SELECT updated_at FROM write_order WHERE id=10"));
    }

    [Fact]
    public void MissingGeneratorFailsOnlyForMissingLongIds()
    {
        using var host = Build();
        using var scope = host.Services.CreateScope();
        var db = Open(scope);
        db.Insertable(new WriteOrder { Id = 300 }).ExecuteCommand();
        var error = Assert.Throws<InvalidOperationException>(() =>
            db.Insertable(new WriteOrder()).ExecuteCommand());
        Assert.Contains(nameof(SqlSugarLongIdGenerator), error.Message);
        Assert.Equal(1, db.Queryable<WriteOrder>().Count());
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(0L)]
    [InlineData(null)]
    public void RejectedGeneratorStopsTheWrite(long? id)
    {
        var builder = CreateBuilder();
        builder.Services.AddScoped<SqlSugarLongIdGenerator>(_ => source =>
            id ?? throw new InvalidOperationException("lease lost"));
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var db = Open(scope);
        Assert.Throws<InvalidOperationException>(() => db.Insertable(new WriteOrder()).ExecuteCommand());
        Assert.Equal(0, db.Queryable<WriteOrder>().Count());
    }

    [Fact]
    public void NullableKeysAndBatchInsertPreserveSuppliedIdsAndSkipIdentity()
    {
        var builder = CreateBuilder();
        var current = 1000L;
        builder.Services.AddScoped<SqlSugarLongIdGenerator>(_ => source => ++current);
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var db = Open(scope);
        db.Ado.ExecuteCommand("""
            CREATE TABLE nullable_keys (id INTEGER PRIMARY KEY);
            CREATE TABLE auto_keys (id INTEGER PRIMARY KEY AUTOINCREMENT, label TEXT);
            """);
        var rows = new[] { new OptionalKey(), new OptionalKey { Id = 120 }, new OptionalKey { Id = 0 } };
        db.Insertable(rows).ExecuteCommand();
        Assert.Equal(new long?[] { 1001, 120, 1002 }, rows.Select(row => row.Id));
        Assert.Equal(3, db.Queryable<OptionalKey>().Count());
        db.Insertable(new IdentityKey { Label = "auto" }).ExecuteCommand();
        Assert.Equal(1, db.Queryable<IdentityKey>().First().Id);
        Assert.Equal(1002, current);
    }

    [Fact]
    public void OnlyEmptyStringAndGuidKeysAreAssigned()
    {
        using var host = Build();
        using var scope = host.Services.CreateScope();
        var db = Open(scope);
        db.Ado.ExecuteCommand("""
            CREATE TABLE string_keys (id TEXT PRIMARY KEY);
            CREATE TABLE guid_keys (id TEXT PRIMARY KEY);
            """);
        var text = new StringKey();
        var existing = new StringKey { Id = "explicit" };
        db.Insertable(text).ExecuteCommand();
        db.Insertable(existing).ExecuteCommand();
        Assert.True(Guid.TryParseExact(text.Id, "N", out _));
        Assert.Equal("explicit", existing.Id);
        var id = Guid.NewGuid();
        var guids = new[] { new GuidKey(), new GuidKey { Id = Guid.Empty }, new GuidKey { Id = id } };
        foreach (var row in guids)
        {
            db.Insertable(row).ExecuteCommand();
        }

        Assert.All(guids, row => Assert.NotEqual(Guid.Empty, row.Id.GetValueOrDefault()));
        Assert.Equal(id, guids[^1].Id);
        Assert.Equal(3, db.Queryable<GuidKey>().Count());
    }

    [Fact]
    public void AutoFillUsesEachSourceSettingsAndTheNamedClientId()
    {
        _db.Seed("Main");
        _db.Seed("Sales");
        var builder = _db.CreateBuilder("Main", "Sales");
        builder.Configuration["DbConnection:ConnectionConfigs:1:AopSettings:EnableIdAutoFill"] = "true";
        builder.Services.AddScoped<SqlSugarLongIdGenerator>(_ => source => source == "Sales" ? 35 : 40);
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var sources = scope.ServiceProvider.GetRequiredService<ISqlSugarService>();
        var main = new OptionalKey();
        var sales = new OptionalKey();
        foreach (var pair in new[] { ("Main", main), ("Sales", sales) })
        {
            var db = sources.Get(pair.Item1);
            db.Ado.ExecuteCommand("CREATE TABLE nullable_keys (id INTEGER PRIMARY KEY)");
            db.Insertable(pair.Item2).ExecuteCommand();
        }

        Assert.Null(main.Id);
        Assert.Equal(35, sales.Id);
    }

    [Fact]
    public void NonTemporalAuditPropertyFailsBeforeSql()
    {
        var builder = CreateBuilder();
        builder.Configuration["DbConnection:ConnectionConfigs:0:AopSettings:CreateTimeFields:0"] = "Label";
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var db = Open(scope);
        Assert.Throws<InvalidOperationException>(() =>
            db.Insertable(new WriteOrder { Id = 1 }).ExecuteCommand());
        Assert.Equal(0, db.Queryable<WriteOrder>().Count());
    }

    [Fact]
    public void WriteRulesSkipGeneratedIgnoredAndUpdateOnlyProperties()
    {
        var builder = CreateBuilder();
        var fields = new List<string>();
        builder.Services.AddScoped<SqlSugarEntityAudit>(_ => (source, value, field) =>
            fields.Add(field.PropertyName));
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var row = new ManagedColumns { Id = 13, Label = "example" };
        db.Insertable(row).ToSql();
        Assert.Equal(["InsertOnly", "Label"], fields.Order());
        Assert.Equal(default(DateTime), row.CreatedAt);
        Assert.Equal(default(DateTime), row.UpdatedAt);
        fields.Clear();
        db.Updateable(row).ToSql();
        Assert.Equal(["Label", "UpdateOnly"], fields.Order());
        Assert.Equal(default(DateTime), row.UpdatedAt);
    }

    [Fact]
    public void PreparedObjectRetainsItsIdOnActualWrite()
    {
        var builder = CreateBuilder();
        var next = 100L;
        builder.Services.AddScoped<SqlSugarLongIdGenerator>(_ => source => ++next);
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var db = Open(scope);
        var row = new WriteOrder();
        db.Insertable(row).ToSql();
        Assert.Equal(101, row.Id);
        db.Insertable(row).ExecuteCommand();
        Assert.Equal(101, next);
        Assert.Equal(row.Id, db.Queryable<WriteOrder>().First().Id);
    }

    private IHost Build(bool enable = true) => CreateBuilder(enable).Build();

    private HostApplicationBuilder CreateBuilder(bool enable = true)
    {
        _db.Seed("Main");
        var builder = _db.CreateBuilder("Main");
        const string item = "DbConnection:ConnectionConfigs:0";
        builder.Configuration[$"{item}:DbSettings:EnableUnderLine"] = "true";
        if (enable)
        {
            builder.Configuration[$"{item}:AopSettings:EnableIdAutoFill"] = "true";
            builder.Configuration[$"{item}:AopSettings:CreateTimeFields:0"] = "CreatedAt";
            builder.Configuration[$"{item}:AopSettings:UpdateTimeFields:0"] = "UpdatedAt";
        }

        return builder;
    }

    private static ISqlSugarClient Open(IServiceScope scope)
    {
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        db.Ado.ExecuteCommand("""
            CREATE TABLE write_order (
                id INTEGER PRIMARY KEY,
                label TEXT,
                created_at DATETIME,
                updated_at TEXT,
                writer INTEGER
            );
            """);
        return db;
    }

    public void Dispose() => _db.Dispose();

    private sealed class Actor
    {
        public long Id { get; set; }
        public List<string> Keys { get; } = [];
        public List<(string Source, string Property)> Fields { get; } = [];
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

[SugarTable]
public sealed class WriteOrder
{
    [SugarColumn(IsPrimaryKey = true)]
    public long Id { get; set; }
    [SugarColumn]
    public string? Label { get; set; }
    [SugarColumn]
    public DateTime? CreatedAt { get; set; }
    [SugarColumn]
    public DateTimeOffset? UpdatedAt { get; set; }
    [SugarColumn]
    public long? Writer { get; set; }
    [SugarColumn(IsIgnore = true)]
    public string? Ignored { get; set; }
}

[SugarTable("nullable_keys")]
public sealed class OptionalKey
{
    [SugarColumn(IsPrimaryKey = true)]
    public long? Id { get; set; }
}

[SugarTable("auto_keys")]
public sealed class IdentityKey
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public long Id { get; set; }
    public string? Label { get; set; }
}

[SugarTable("guid_keys")]
public sealed class GuidKey
{
    [SugarColumn(IsPrimaryKey = true)]
    public Guid? Id { get; set; }
}

[SugarTable("string_keys")]
public sealed class StringKey
{
    [SugarColumn(IsPrimaryKey = true)]
    public string? Id { get; set; }
}

[SugarTable("managed_columns")]
public sealed class ManagedColumns
{
    [SugarColumn(IsPrimaryKey = true)]
    public long Id { get; set; }
    public string Label { get; set; } = "";
    [SugarColumn(InsertServerTime = true)]
    public DateTime CreatedAt { get; set; }
    [SugarColumn(InsertServerTime = true, UpdateServerTime = true)]
    public DateTime UpdatedAt { get; set; }
    [SugarColumn(IsOnlyIgnoreUpdate = true)]
    public int InsertOnly { get; set; }
    [SugarColumn(IsOnlyIgnoreInsert = true)]
    public int UpdateOnly { get; set; }
    [SugarColumn(IsIgnore = true)]
    public string? Ignored { get; set; }
}
