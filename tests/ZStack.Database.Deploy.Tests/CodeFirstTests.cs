using System.Text.Json;
using SqlSugar;

namespace ZStack.Database.Deploy.Tests;

public sealed class CodeFirstTests
{
    private static readonly string[] AssemblyArgs = ["--assembly", typeof(CatalogRow).Assembly.Location];

    private static void Configure(DeploymentFixture db, bool underline = false, string? name = null,
        string? source = null, bool fail = false)
    {
        db.Write("seed.sql", "INSERT INTO catalog(id, item_label) VALUES(1, 'first');");
        db.Write("update.sql", fail ? "INSERT INTO missing VALUES(2);" : "ALTER TABLE catalog ADD COLUMN qty INTEGER;");
        db.Write("db.json", JsonSerializer.Serialize(new
        {
            DbConnection = new
            {
                ConnectionConfigs = new[]
                {
                    new
                    {
                        ConfigId = source,
                        DbType = "Sqlite",
                        ConnectionString = "Data Source=app.db",
                        DbSettings = new { EnableUnderLine = underline }
                    }
                }
            },
            DatabaseDeployment = new Dictionary<string, object>
            {
                [source ?? "Main"] = new object[]
                {
                    new { Version = 1, CodeFirst = new[] { name ?? typeof(CatalogRow).FullName } },
                    new { Version = 2, Script = "seed.sql" },
                    new { Version = 3, Script = "update.sql" }
                }
            }
        }));
    }

    [Fact]
    public void EntitySqlAndHistoryUseTheSameTransactionAndPreview()
    {
        using var db = new DeploymentFixture();
        Configure(db);
        var plan = db.Run("plan", AssemblyArgs);
        Assert.Equal("snapshot", plan.GetProperty("planMode").GetString());
        Assert.Equal("Sqlite", plan.GetProperty("provider").GetString());
        Assert.Equal("catalog", plan.GetProperty("steps")[0].GetProperty("tables")[0].GetString());
        // 兼容首版 CodeFirst 生成的历史。新增操作不得改变旧表的映射指纹。
        Assert.Equal("208E419E213229034944A1528257D49CC222E367696E32C1969D60A6E954E288",
            plan.GetProperty("steps")[0].GetProperty("checksum").GetString());
        Assert.False(File.Exists(db.Database));

        db.Run("apply", [.. AssemblyArgs, "--create", "--to", "1"]);
        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM catalog"));
        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM pragma_table_info('catalog') WHERE name='Ignored'"));
        var bytes = File.ReadAllBytes(db.Database);
        db.Run("plan", AssemblyArgs);
        Assert.Equal(bytes, File.ReadAllBytes(db.Database));
        db.Run("apply", AssemblyArgs);
        var again = db.Run("apply", AssemblyArgs);
        Assert.Equal("applied", again.GetProperty("steps")[0].GetProperty("state").GetString());
        Assert.Equal("first", db.Scalar("SELECT item_label FROM catalog WHERE id=1 AND qty IS NULL"));
        Assert.Equal(3L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
    }

    [Fact]
    public void FailedSqlRollsBackCodeFirstIncludingHistoryInAnExistingDatabase()
    {
        using var db = new DeploymentFixture();
        Configure(db, fail: true);
        using (var connection = db.Open(Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE untouched(id INTEGER);";
            command.ExecuteNonQuery();
        }

        db.Invoke(5, "plan", AssemblyArgs);
        db.Invoke(5, "apply", AssemblyArgs);
        Assert.Null(db.Scalar("SELECT name FROM sqlite_schema WHERE name='catalog'"));
        Assert.Null(db.Scalar("SELECT name FROM sqlite_schema WHERE name='__zstack_migrations'"));
        Assert.Equal("untouched", db.Scalar("SELECT name FROM sqlite_schema WHERE name='untouched'"));
    }

    [Fact]
    public void AllEntityTablesAreCheckedBeforeStartingANonAtomicVersion()
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(new[]
        {
            new { Version = 1, CodeFirst = new[] { typeof(CatalogRow).FullName, typeof(InventoryRow).FullName } }
        });
        var request = Request.Parse(["plan", "--config", db.Config, .. AssemblyArgs]);
        var step = Assert.Single(Deployment.Load(request).Migrations);
        using var connection = db.Open(Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate);
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE InventoryRow(id INTEGER);";
        command.ExecuteNonQuery();
        var marked = false;
        Assert.Throws<HistoryError>(() => CodeFirstRunner.Execute(connection, null, step,
            TestContext.Current.CancellationToken, () => marked = true));
        Assert.False(marked);
        Assert.Null(db.Scalar("SELECT name FROM sqlite_schema WHERE name = 'catalog'"));
    }

    [Fact]
    public void ExistingTableWithUnrelatedColumnsCannotBeSynchronizedImplicitly()
    {
        using var db = new DeploymentFixture();
        Configure(db);
        using (var connection = db.Open(Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE catalog(legacy TEXT); INSERT INTO catalog VALUES ('keep');";
            command.ExecuteNonQuery();
        }

        db.Invoke(3, "plan", AssemblyArgs);
        db.Invoke(3, "apply", AssemblyArgs);
        Assert.Equal("keep", db.Scalar("SELECT legacy FROM catalog"));
    }

    [Fact]
    public void EntityNameAndMappingChangesInvalidateDeployedVersions()
    {
        using var db = new DeploymentFixture();
        Configure(db, true, typeof(InventoryRow).FullName);
        db.Run("apply", [.. AssemblyArgs, "--create", "--to", "1"]);
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM pragma_table_info('inventory_row') WHERE name='item_name'"));
        Configure(db, false, typeof(InventoryRow).FullName);
        db.Invoke(3, "status", AssemblyArgs);
        Configure(db, true);
        db.Invoke(3, "apply", AssemblyArgs);
    }

    [Fact]
    public void RequiresExplicitAssemblyAndMatchingTenant()
    {
        using var db = new DeploymentFixture();
        Configure(db, name: typeof(TenantRow).FullName);
        db.Invoke(2, "apply", "--create");
        db.Invoke(2, "plan", AssemblyArgs);
        Configure(db, name: typeof(TenantRow).FullName, source: "Sales");
        db.Run("apply", [.. AssemblyArgs, "--source", "Sales", "--create", "--to", "1"]);
        Assert.Equal("Sales", db.Scalar("SELECT source FROM __zstack_migrations"));
    }

    [Fact]
    public void SystemTableTakesPriorityOverTenant()
    {
        using var db = new DeploymentFixture();
        Configure(db, name: typeof(SystemRow).FullName, source: "Sales");
        db.Invoke(2, "plan", [.. AssemblyArgs, "--source", "Sales"]);
        Configure(db, name: typeof(SystemRow).FullName);
        db.Run("plan", [.. AssemblyArgs, "--to", "1"]);
    }

    [Theory]
    [InlineData("NoSuchType")]
    [InlineData("ZStack.Database.Deploy.Tests.CodeFirstTests")]
    [InlineData("ZStack.Database.Deploy.Tests.ReservedRow")]
    public void UnknownUnmarkedOrReservedEntitiesFailBeforeCreation(string name)
    {
        using var db = new DeploymentFixture();
        Configure(db, name: name);
        db.Invoke(2, "apply", [.. AssemblyArgs, "--create"]);
        Assert.False(File.Exists(db.Database));
    }

    [Fact]
    public void OnlyOneMigrationKindAndOneDeclarationPerTableAreAllowed()
    {
        using var db = new DeploymentFixture();
        var name = typeof(CatalogRow).FullName!;
        foreach (var item in new object[]
        {
            new { Version = 1, CodeFirst = Array.Empty<string>() },
            new { Version = 1, CodeFirst = new[] { name }, Script = "seed.sql" },
            new { Version = 1, CodeFirst = new[] { name }, Shards = new[] { "a" } },
            new { Version = 1, CodeFirst = new[] { name, name } }
        })
        {
            db.ConfigureSource(new[] { item });
            db.Invoke(2, "plan", AssemblyArgs);
        }
    }
}

[SugarTable("catalog")]
public sealed class CatalogRow
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "item_label", Length = 48)]
    public string Label { get; set; } = "";

    [SugarColumn(IsIgnore = true)]
    public string? Ignored { get; set; }
}

[SugarTable]
public sealed class InventoryRow
{
    [SugarColumn]
    public string ItemName { get; set; } = "";
}

[SugarTable("tenant_data"), Tenant("Sales")]
public sealed class TenantRow
{
    public int Id { get; set; }
}

[SugarTable("system_data"), Tenant("Sales"), ZStack.SqlSugar.SysTable]
public sealed class SystemRow
{
    public int Id { get; set; }
}

[SugarTable("__zstack_migrations")]
public sealed class ReservedRow
{
    public int Id { get; set; }
}
