using Microsoft.Data.Sqlite;
using SqlSugar;

namespace ZStack.Database.Deploy.Tests;

public sealed class IncrementalTests
{
    private static readonly string[] AssemblyArgs = ["--assembly", typeof(CatalogRow).Assembly.Location];
    private static object Create => new { Version = 1, CodeFirst = new[] { typeof(CatalogRow).FullName } };
    private static object Add(Type type, int version = 3) => new { Version = version, AddColumns = new[] { type.FullName } };

    private static object Seed(int version, Type source, string mode = "InsertOnly", params string[] columns) =>
        new { Version = version, Seed = new { Source = source.FullName, Mode = mode, UpdateColumns = columns } };

    private static object[] Common =>
    [
        Create,
        new { Version = 2, Seed = new { Source = typeof(CatalogSeed).FullName } },
        Add(typeof(CatalogV2)),
        Seed(4, typeof(CatalogSeedV2), "Upsert", "note"),
        Seed(5, typeof(CatalogSeedV2), "Upsert", "note"),
        Seed(6, typeof(CatalogSeedV2), "InsertOnly")
    ];

    [Fact]
    public void IncrementalDeploymentPreservesRowsAndOnlyUpdatesApprovedColumns()
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(Common);
        var baseline = db.Run("apply", [.. AssemblyArgs, "--create", "--to", "2"]);
        Assert.Equal(1, baseline.GetProperty("steps")[1].GetProperty("changedRows").GetInt64());
        var bytes = File.ReadAllBytes(db.Database);
        var preview = db.Run("plan", AssemblyArgs).GetProperty("steps");
        Assert.Equal("catalog.note", preview[2].GetProperty("addedColumns")[0].GetString());
        Assert.Equal("Upsert", preview[3].GetProperty("seedMode").GetString());
        Assert.Equal(2, preview[3].GetProperty("changedRows").GetInt64());
        Assert.Equal(bytes, File.ReadAllBytes(db.Database));
        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM pragma_table_info('catalog') WHERE name='note'"));

        db.Run("apply", [.. AssemblyArgs, "--to", "3"]);
        Assert.Equal(DBNull.Value, db.Scalar("SELECT note FROM catalog WHERE id=1"));
        var changes = db.Run("apply", AssemblyArgs).GetProperty("steps");
        Assert.Equal(2L, changes[3].GetProperty("changedRows").GetInt64());
        Assert.Equal(0L, changes[4].GetProperty("changedRows").GetInt64());
        Assert.Equal(0L, changes[5].GetProperty("changedRows").GetInt64());
        Assert.Equal(2L, db.Scalar("SELECT COUNT(*) FROM catalog"));
        Assert.Equal("first", db.Scalar("SELECT item_label FROM catalog WHERE id=1"));
        Assert.Equal("'; DROP TABLE catalog; --", db.Scalar("SELECT note FROM catalog WHERE id=1"));
        Assert.Equal(DBNull.Value, db.Scalar("SELECT note FROM catalog WHERE id=2"));
        Assert.DoesNotContain("DROP TABLE", changes.GetRawText());
        var again = db.Run("apply", AssemblyArgs);
        Assert.All(again.GetProperty("steps").EnumerateArray(), s => Assert.Equal("applied", s.GetProperty("state").GetString()));
        Assert.Equal(6L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
    }

    [Fact]
    public void FailedStatementRollsBackAddedColumnsTypedSeedsAndHistory()
    {
        using var db = new DeploymentFixture();
        db.Write("failure.sql", "INSERT INTO catalog(id,item_label) VALUES(1,'duplicate');");
        db.ConfigureSource((object[])[.. Common, new { Version = 7, Script = "failure.sql" }]);
        db.Run("apply", [.. AssemblyArgs, "--create", "--to", "2"]);
        db.Invoke(5, "plan", AssemblyArgs);
        db.Invoke(5, "apply", AssemblyArgs);
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM catalog"));
        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM pragma_table_info('catalog') WHERE name='note'"));
        Assert.Equal(2L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
    }

    [Fact]
    public void SeedValuesAndWritePolicyAreIncludedInHistory()
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(new[] { Create, Seed(2, typeof(VariableSeed)) });
        VariableSeed.Value = "original";
        db.Run("apply", [.. AssemblyArgs, "--create"]);
        VariableSeed.Value = "modified";
        db.Invoke(3, "status", AssemblyArgs);
        VariableSeed.Value = "original";
        db.ConfigureSource(new[] { Create, Seed(2, typeof(VariableSeed), "Upsert", "item_label") });
        db.Invoke(3, "apply", AssemblyArgs);
        Assert.Equal("original", db.Scalar("SELECT item_label FROM catalog"));
    }

    [Theory]
    [InlineData("ALTER TABLE catalog ADD COLUMN note varchar(80) NULL;")]
    [InlineData("ALTER TABLE catalog RENAME COLUMN item_label TO other;")]
    [InlineData("DROP TABLE catalog; CREATE TABLE catalog(id INTEGER PRIMARY KEY, item_label INTEGER NOT NULL);")]
    [InlineData("DROP TABLE catalog; CREATE TABLE catalog(id INTEGER NOT NULL, item_label varchar(48) NOT NULL);")]
    public void LiveDriftStopsBeforeNonAtomicMarker(string sql)
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(new[] { Create, Add(typeof(CatalogV2)) });
        db.Run("apply", [.. AssemblyArgs, "--create", "--to", "1"]);
        using var connection = db.Open(SqliteOpenMode.ReadWrite);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
        var request = Request.Parse(["plan", "--config", db.Config, .. AssemblyArgs]);
        var step = Deployment.Load(request).Migrations[1];
        var marked = false;
        Assert.Throws<HistoryError>(() => CodeFirstRunner.Execute(connection, null, step,
            TestContext.Current.CancellationToken, () => marked = true));
        Assert.False(marked);
        db.Invoke(3, "plan", AssemblyArgs);
        db.Invoke(3, "apply", AssemblyArgs);
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
    }

    [Theory]
    [InlineData(typeof(CatalogRow))]
    [InlineData(typeof(CatalogRemoved))]
    [InlineData(typeof(CatalogChanged))]
    [InlineData(typeof(CatalogNonNullable))]
    [InlineData(typeof(CatalogDefault))]
    [InlineData(typeof(TenantRow))]
    public void AddColumnsRejectsNoOpsDeletionsChangesUnsafeAdditionsOrWrongTenant(Type next)
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(new[] { Create, Add(next) });
        db.Invoke(2, "apply", [.. AssemblyArgs, "--create"]);
        Assert.False(File.Exists(db.Database));
    }

    [Fact]
    public void InvalidSeedOrMixedKindsFailBeforeCreatingDatabase()
    {
        using var db = new DeploymentFixture();
        var entity = typeof(CatalogV2).FullName!;
        foreach (var invalid in new[]
        {
            Seed(2, typeof(CatalogSeed), "Upsert"),
            Seed(2, typeof(CatalogSeed), "Upsert", "id"),
            Seed(2, typeof(CatalogSeed), "Upsert", "Label"),
            Seed(2, typeof(CatalogSeed), "Upsert", "item_label", "item_label"),
            Seed(2, typeof(CatalogSeed), "InsertOnly", "item_label"),
            Seed(2, typeof(CatalogSeed), "Replace"),
            Seed(2, typeof(DuplicateSeed)),
            Seed(2, typeof(CatalogSeedV2)),
            Seed(2, typeof(CatalogRow)),
            Seed(2, typeof(ThrowingSeed)),
            new { Version = 2, Seed = new { Source = typeof(CatalogSeed).FullName, Unknown = 42 } },
            new { Version = 2, AddColumns = new[] { entity }, CodeFirst = new[] { entity } },
            new { Version = 2, AddColumns = new[] { entity }, Shards = new[] { "a" } }
        })
        {
            db.ConfigureSource(new[] { Create, invalid });
            var error = db.Invoke(2, "apply", [.. AssemblyArgs, "--create"]);
            Assert.DoesNotContain("secret", error.GetProperty("message").GetString());
            Assert.False(File.Exists(db.Database));
        }
    }

    [Fact]
    public void AllPrimaryKeyPartsAreBoundForUpdatesAndNullAssignments()
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(new object[]
        {
            new { Version = 1, CodeFirst = new[] { typeof(LocaleRow).FullName } },
            Seed(2, typeof(InitialLocaleRows)),
            Seed(3, typeof(ChangedLocaleRows), "Upsert", "label"),
            Seed(4, typeof(ChangedLocaleRows), "Upsert", "label")
        });
        var result = db.Run("apply", [.. AssemblyArgs, "--create"]).GetProperty("steps");
        Assert.Equal(2L, result[1].GetProperty("changedRows").GetInt64());
        Assert.Equal(1L, result[2].GetProperty("changedRows").GetInt64());
        Assert.Equal(0L, result[3].GetProperty("changedRows").GetInt64());
        Assert.Equal(DBNull.Value, db.Scalar("SELECT label FROM locales WHERE region = 'zh'"));
        Assert.Equal("original", db.Scalar("SELECT label FROM locales WHERE region = 'en'"));
    }

    [Fact]
    public void MultipleAdditionsRemainNullableForExistingRows()
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(new[]
        {
            Create,
            Seed(2, typeof(CatalogSeed)),
            Add(typeof(CatalogNumbers)),
            Add(typeof(CatalogNumbersV2), 4)
        });
        var steps = db.Run("apply", [.. AssemblyArgs, "--create"]).GetProperty("steps");
        Assert.Equal(2, steps[2].GetProperty("addedColumns").GetArrayLength());
        Assert.Equal("catalog.price", steps[3].GetProperty("addedColumns")[0].GetString());
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM catalog WHERE qty IS NULL AND rank_id IS NULL AND price IS NULL"));
    }

    [Fact]
    public void ScalarConversionsPreserveValuesAndSkipUnchangedRows()
    {
        using var db = new DeploymentFixture();
        string[] columns = ["active", "price", "stamp", "token", "rank_id", "qty"];
        db.ConfigureSource(new[]
        {
            Create,
            Add(typeof(CatalogScalars)),
            Seed(4, typeof(ScalarSeed)),
            Seed(5, typeof(ScalarSeed), "Upsert", columns)
        });
        var steps = db.Run("apply", [.. AssemblyArgs, "--create"]).GetProperty("steps");
        Assert.Equal(1L, steps[2].GetProperty("changedRows").GetInt64());
        Assert.Equal(0L, steps[3].GetProperty("changedRows").GetInt64());
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM catalog WHERE active = 1 AND qty = 3 AND price = 15.75 AND rank_id = 4000000000"));
    }

    [Fact]
    public void NumericKeysWithDifferentDecimalScalesAreDuplicates()
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(new object[]
        {
            new { Version = 1, CodeFirst = new[] { typeof(DecimalRow).FullName } },
            Seed(2, typeof(DecimalSeed))
        });
        db.Invoke(2, "apply", [.. AssemblyArgs, "--create"]);
        Assert.False(File.Exists(db.Database));
    }

    [Fact]
    public void InsertOnlyNeverOverwritesExistingRows()
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(new[] { Create, Seed(2, typeof(CatalogSeed)), Seed(3, typeof(OtherSeed)) });
        var steps = db.Run("apply", [.. AssemblyArgs, "--create"]).GetProperty("steps");
        Assert.Equal("InsertOnly", steps[2].GetProperty("seedMode").GetString());
        Assert.Equal(0L, steps[2].GetProperty("changedRows").GetInt64());
        Assert.Equal("first", db.Scalar("SELECT item_label FROM catalog WHERE id=1"));
    }

    [Fact]
    public void IdentityOrUnkeyedEntitiesNeverWriteRows()
    {
        using var db = new DeploymentFixture();
        foreach (var (table, seed) in new[]
        {
            (typeof(CatalogWithIdentity), typeof(IdentitySeed)), (typeof(NoKeyRow), typeof(NoKeySeed))
        })
        {
            db.ConfigureSource(new object[]
            {
                new { Version = 1, CodeFirst = new[] { table.FullName! } },
                Seed(2, seed)
            });
            db.Invoke(2, "apply", [.. AssemblyArgs, "--create"]);
            Assert.False(File.Exists(db.Database));
        }
    }

    [Fact]
    public void MissingOrOutdatedVersionsAreRefused()
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(new[] { Add(typeof(CatalogV2)) });
        db.Invoke(2, "plan", AssemblyArgs);
        db.ConfigureSource(new[] { Seed(1, typeof(CatalogSeed)) });
        db.Invoke(2, "plan", AssemblyArgs);
        db.ConfigureSource(new[] { Create, Add(typeof(CatalogV2)), Seed(4, typeof(CatalogSeed)) });
        db.Invoke(2, "plan", AssemblyArgs);
    }
}

[SugarTable("catalog")]
public class CatalogMapping
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "item_label", Length = 48)]
    public string Label { get; set; } = "";
}

[SugarTable("catalog")]
public sealed class CatalogV2 : CatalogMapping
{
    [SugarColumn(ColumnName = "note", IsNullable = true, Length = 80)]
    public string? Note { get; set; }
}

[SugarTable("catalog")]
public sealed class CatalogRemoved
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }
}

[SugarTable("catalog")]
public sealed class CatalogChanged
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "item_label", Length = 128)]
    public string Label { get; set; } = "";

    [SugarColumn(IsNullable = true)]
    public int? Extra { get; set; }
}

[SugarTable("catalog")]
public sealed class CatalogNonNullable : CatalogMapping
{
    public int Quantity { get; set; }
}

[SugarTable("catalog")]
public sealed class CatalogDefault : CatalogMapping
{
    [SugarColumn(IsNullable = true, DefaultValue = "0")]
    public int? Quantity { get; set; }
}

public static class CatalogSeed
{
    public static IReadOnlyList<CatalogRow> Rows => [new() { Id = 1, Label = "first" }];
}

public static class CatalogSeedV2
{
    public static IReadOnlyList<CatalogV2> Rows =>
    [
        new() { Id = 1, Label = "ignored", Note = "'; DROP TABLE catalog; --" },
        new() { Id = 2, Label = "second" }
    ];
}

public static class DuplicateSeed
{
    public static IReadOnlyList<CatalogRow> Rows => [new() { Id = 4 }, new() { Id = 4 }];
}

public static class VariableSeed
{
    internal static string Value { get; set; } = "";
    public static IReadOnlyList<CatalogRow> Rows => [new() { Id = 1, Label = Value }];
}

public static class ThrowingSeed
{
    public static IReadOnlyList<CatalogRow> Rows => throw new InvalidOperationException("secret");
}

[SugarTable("locales")]
public sealed class LocaleRow
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "region", Length = 8, IsPrimaryKey = true)]
    public string Region { get; set; } = "";

    [SugarColumn(ColumnName = "label", Length = 48, IsNullable = true)]
    public string? Label { get; set; }
}

public static class InitialLocaleRows
{
    public static IReadOnlyList<LocaleRow> Rows =>
    [
        new() { Id = 1, Region = "zh", Label = "old" },
        new() { Id = 1, Region = "en", Label = "original" }
    ];
}

public static class ChangedLocaleRows
{
    public static IReadOnlyList<LocaleRow> Rows => [new() { Id = 1, Region = "zh" }];
}

[SugarTable("catalog")]
public class CatalogNumbers : CatalogMapping
{
    [SugarColumn(ColumnName = "qty", IsNullable = true)]
    public int? Qty { get; set; }

    [SugarColumn(ColumnName = "rank_id", IsNullable = true)]
    public long? RankId { get; set; }
}

[SugarTable("catalog")]
public sealed class CatalogNumbersV2 : CatalogNumbers
{
    [SugarColumn(ColumnName = "price", Length = 10, DecimalDigits = 2, IsNullable = true)]
    public decimal? Price { get; set; }
}

public static class OtherSeed
{
    public static IReadOnlyList<CatalogRow> Rows => [new() { Id = 1, Label = "changed" }];
}

[SugarTable("identity_rows")]
public sealed class CatalogWithIdentity
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public int Id { get; set; }
}

public static class IdentitySeed
{
    public static IReadOnlyList<CatalogWithIdentity> Rows => [new() { Id = 1 }];
}

[SugarTable("unkeyed_rows")]
public sealed class NoKeyRow
{
    public int Id { get; set; }
}

public static class NoKeySeed
{
    public static IReadOnlyList<NoKeyRow> Rows => [new() { Id = 1 }];
}

[SugarTable("catalog")]
public sealed class CatalogScalars : CatalogNumbers
{
    [SugarColumn(ColumnName = "active", IsNullable = true)]
    public bool? Active { get; set; }

    [SugarColumn(ColumnName = "price", Length = 10, DecimalDigits = 2, IsNullable = true)]
    public decimal? Price { get; set; }

    [SugarColumn(ColumnName = "stamp", IsNullable = true)]
    public DateTime? Stamp { get; set; }

    [SugarColumn(ColumnName = "token", IsNullable = true)]
    public Guid? Token { get; set; }
}

public static class ScalarSeed
{
    public static IReadOnlyList<CatalogScalars> Rows =>
    [
        new()
        {
            Id = 1,
            Label = "typed",
            Active = true,
            Qty = 3,
            Price = 15.75m,
            Stamp = new DateTime(2026, 2, 3, 12, 19, 57, DateTimeKind.Unspecified),
            Token = Guid.Parse("3836A2AF-CDC6-4040-9AD1-1AD7E81C7D18"),
            RankId = 4000000000
        }
    ];
}

[SugarTable("prices")]
public sealed class DecimalRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 10, DecimalDigits = 2)]
    public decimal Price { get; set; }
}

public static class DecimalSeed
{
    public static IReadOnlyList<DecimalRow> Rows => [new() { Price = 1m }, new() { Price = 1.00m }];
}
