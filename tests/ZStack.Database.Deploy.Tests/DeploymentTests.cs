using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ZStack.SqlSugar;

namespace ZStack.Database.Deploy.Tests;

public sealed class DeploymentTests
{
    private const string Table = "CREATE TABLE orders (id INTEGER PRIMARY KEY, label TEXT);";
    private const string Seed = "INSERT INTO orders VALUES(1, 'pending');";

    [Fact]
    public void InspectAndPreviewMissingDatabaseWithoutCreatingFiles()
    {
        using var db = new DeploymentFixture();
        db.Configure(Table, Seed);
        var status = db.Run("status");
        Assert.True(status.GetProperty("requiresCreation").GetBoolean());
        Assert.Equal("pending", State(status, 0));
        var plan = db.Run("plan");
        Assert.Equal("planned", State(plan, 1));
        Assert.Equal(0, plan.GetProperty("currentVersion").GetInt64());
        Assert.Equal(2, plan.GetProperty("targetVersion").GetInt64());
        Assert.Equal(1, plan.GetProperty("steps")[1].GetProperty("changedRows").GetInt64());
        db.Invoke(2, "apply");
        Assert.False(File.Exists(db.Database));
        Assert.Empty(Directory.GetFiles(db.Root, "*.tmp"));
    }

    [Fact]
    public void PreviewAndApplyIncrementalDdlAndSeedOnce()
    {
        using var db = new DeploymentFixture();
        db.Configure(Table, Seed,
            "ALTER TABLE orders ADD COLUMN amount INTEGER NOT NULL DEFAULT 0;",
            "UPDATE orders SET label = 'paid', amount = amount + 10 WHERE id = 1;");
        var first = db.Run("apply", "--create", "--to", "2");
        Assert.True(first.GetProperty("created").GetBoolean());
        Assert.Equal("executed", State(first, 1));
        Assert.Equal("deferred", State(first, 2));
        var original = File.ReadAllBytes(db.Database);

        var status = db.Run("status");
        Assert.Equal("applied", State(status, 0));
        Assert.Equal("pending", State(status, 2));
        var plan = db.Run("plan");
        Assert.Equal(2, plan.GetProperty("currentVersion").GetInt64());
        Assert.Equal("planned", State(plan, 3));
        Assert.Equal(original, File.ReadAllBytes(db.Database));
        Assert.Equal("pending", db.Scalar("SELECT label FROM orders"));
        Assert.Equal(2L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));

        var upgrade = db.Run("apply");
        Assert.Equal(2, upgrade.GetProperty("previousVersion").GetInt64());
        Assert.Equal(4, upgrade.GetProperty("currentVersion").GetInt64());
        var repeated = db.Run("apply", "--create");
        Assert.False(repeated.GetProperty("created").GetBoolean());
        Assert.All(repeated.GetProperty("steps").EnumerateArray(), step =>
        {
            Assert.Equal("applied", step.GetProperty("state").GetString());
            Assert.Equal(TimeSpan.Zero, step.GetProperty("appliedUtc").GetDateTimeOffset().Offset);
        });
        Assert.Equal(4L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
        Assert.Equal("paid", db.Scalar("SELECT label FROM orders"));
        Assert.Equal(10L, db.Scalar("SELECT amount FROM orders"));
        db.Invoke(3, "apply", "--to", "1");
        db.Invoke(2, "plan", "--to", "10");
    }

    [Fact]
    public void ExistingFileCanBeInspectedBeforeFirstMigration()
    {
        using var db = new DeploymentFixture();
        db.Configure("INSERT INTO orders VALUES(2, 'paid');");
        using (var connection = db.Open(SqliteOpenMode.ReadWriteCreate))
        {
            using var command = connection.CreateCommand();
            command.CommandText = Table + Seed;
            command.ExecuteNonQuery();
        }

        db.Run("status");
        db.Run("plan");
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM orders"));
        Assert.Null(db.Scalar("SELECT name FROM sqlite_schema WHERE name='__zstack_migrations'"));
        db.Run("apply");
        Assert.Equal(2L, db.Scalar("SELECT COUNT(*) FROM orders"));
    }

    [Fact]
    public void SeparateManifestAndNamedShardsAreRelativeToTheirOwnFiles()
    {
        using var db = new DeploymentFixture();
        db.Write("db.json", """
            {"DbConnection":{"ConnectionConfigs":[
              {"ConfigId":"Main","DbType":"Sqlite","ConnectionString":"Data Source=main.db"},
              {"ConfigId":"Sales","DbType":"Sqlite","ConnectionString":"Data Source=app.db"}
            ]}}
            """);
        db.Write("migration/steps.json", """
            {"DatabaseDeployment":{"Sales":[
              {"Version":7,"Script":"orders.sql","Shards":["Jan","Feb"]},
              {"Version":9,"Script":"orders.sql","Shards":["Mar"]}
            ]}}
            """);
        db.Write("migration/orders.sql", "CREATE TABLE orders_{{shard}}(id INTEGER PRIMARY KEY);");
        string[] args = ["--manifest", Path.Combine(db.Root, "migration", "steps.json"), "--source", "Sales"];
        db.Run("apply", [.. args, "--create", "--to", "7"]);
        Assert.Equal(2L, db.Scalar("SELECT COUNT(*) FROM sqlite_schema WHERE name LIKE 'orders_%'"));
        db.Run("apply", args);
        Assert.Equal(3L, db.Scalar("SELECT COUNT(*) FROM sqlite_schema WHERE name LIKE 'orders_%'"));
        Assert.Equal("Sales", db.Scalar("SELECT source FROM __zstack_migrations WHERE version=9"));
        Assert.False(File.Exists(Path.Combine(db.Root, "main.db")));
    }

    [Fact]
    public void OnlyTenantCanBeDeployedAndQueriedThroughTheRuntime()
    {
        using var db = new DeploymentFixture();
        db.Write("seed.sql", Table + Seed);
        var connection = new SqliteConnectionStringBuilder { DataSource = db.Database, Pooling = false };
        db.ConfigureSource(new[] { new { Version = 1, Script = "seed.sql" } }, connection.ToString(), "Sales");
        db.Invoke(2, "plan");
        db.Invoke(2, "plan", "--source", "sales");
        db.Run("apply", "--source", "Sales", "--create");

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ContentRootPath = db.Root
        });
        builder.Configuration.AddJsonFile(db.Config);
        builder.Services.AddZStackSqlSugar(builder.Configuration.GetRequiredSection("DbConnection"));
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<ISqlSugarService>().Get("Sales");
        Assert.Equal("pending", client.Ado.GetString("SELECT label FROM orders WHERE id = 1"));
    }

    [Fact]
    public void SqliteParsesQuotedSemicolonsCommentsAndTriggerBodies()
    {
        using var db = new DeploymentFixture();
        db.Configure(Table, """
            CREATE TABLE audit (label TEXT);
            CREATE TRIGGER log_insert AFTER INSERT ON orders BEGIN
                INSERT INTO audit VALUES ('COMMIT;');
                INSERT INTO audit VALUES (new.label);
            END;
            -- The next value contains a semicolon;
            INSERT INTO orders VALUES (1, 'a;b');
            """);
        db.Run("apply", "--create");
        Assert.Equal("COMMIT;|a;b", db.Scalar("SELECT group_concat(label, '|') FROM audit"));
    }

    [Fact]
    public void UpgradeAllowsSqliteInternalSchemaChecksAndReadsEveryResult()
    {
        using var db = new DeploymentFixture();
        db.Configure(Table, Seed, """
            ALTER TABLE orders RENAME COLUMN label TO title;
            ALTER TABLE orders ADD COLUMN qty INTEGER DEFAULT 1 CHECK(qty > 0);
            ALTER TABLE orders RENAME TO items;
            SELECT qty FROM items;
            UPDATE items SET qty = 2 RETURNING id;
            UPDATE items SET title = 'ready';
            """);
        db.Run("apply", "--create", "--to", "2");
        db.Run("plan");
        var result = db.Run("apply");
        Assert.Equal(2, result.GetProperty("steps")[2].GetProperty("changedRows").GetInt64());
        Assert.Equal("ready", db.Scalar("SELECT title FROM items WHERE qty = 2"));
    }

    private static string? State(JsonElement report, int index) =>
        report.GetProperty("steps")[index].GetProperty("state").GetString();
}
