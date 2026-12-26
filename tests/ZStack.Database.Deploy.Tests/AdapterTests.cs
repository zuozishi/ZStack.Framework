using System.Data;
using System.Globalization;
using Microsoft.Extensions.Caching.Memory;
using SugarDbType = SqlSugar.DbType;

namespace ZStack.Database.Deploy.Tests;

public sealed class AdapterTests
{
    [Fact]
    public void KingbaseDateColumnsUseTheSameTypeForCreationAndAddition()
    {
        using var catalogCache = new MemoryCache(new MemoryCacheOptions());
        using var catalog = ModelCatalog.CreateClient(SugarDbType.Kdbndp, false, catalogCache);
        var original = catalog.EntityMaintenance.GetEntityInfo<CatalogScalars>().Columns.Single(c => c.DbColumnName == "stamp");
        Assert.Equal("timestamp without time zone", ModelSql.AdditionType(SugarDbType.Kdbndp, original, 2));

        using var executionCache = new MemoryCache(new MemoryCacheOptions());
        using var execution = ModelCatalog.CreateClient(SugarDbType.Kdbndp, false, executionCache);
        KingbaseAdapter.ConfigureCodeFirst(execution);
        var created = execution.EntityMaintenance.GetEntityInfo<CatalogScalars>().Columns.Single(c => c.DbColumnName == "stamp");
        Assert.Equal("timestamp without time zone", created.DataType);
        Assert.True(string.IsNullOrEmpty(original.DataType));
    }

    [Theory]
    [InlineData("pg")]
    [InlineData("oracle")]
    [InlineData("sqlserver")]
    public void KingbaseAcceptsVerifiedServerModes(string mode) => KingbaseAdapter.ValidateMode(mode);

    [Theory]
    [InlineData("mysql")]
    [InlineData("")]
    [InlineData("other")]
    public void KingbaseRejectsUnverifiedServerModes(string mode) =>
        Assert.Throws<InputError>(() => KingbaseAdapter.ValidateMode(mode));

    [Theory]
    [InlineData("Kdbndp", "Host=localhost;Database=demo;Search Path=dbo", "KdbndpConnection", true)]
    [InlineData("Kdbndp", "Host=localhost;Database=demo;Username=test", "KdbndpConnection", true)]
    [InlineData("PostgreSQL", "Host=localhost;Database=demo;Username=test", "NpgsqlConnection", true)]
    [InlineData("SqlServer", "Server=localhost;Initial Catalog=demo;Integrated Security=true", "SqlConnection", true)]
    [InlineData("MySql", "Server=localhost;Database=demo;User ID=test", "MySqlConnection", false)]
    [InlineData("Oracle", "Data Source=localhost:1521/demo;User Id=test", "OracleConnection", false)]
    public void ConfigSelectsAnActualDriverWithoutOpeningIt(string type, string connection, string driver, bool atomic)
    {
        using var db = new DeploymentFixture();
        db.ConfigureSource(new object[]
        {
            new { Version = 1, CodeFirst = new[] { typeof(CatalogRow).FullName } },
            new { Version = 2, AddColumns = new[] { typeof(CatalogV2).FullName } },
            new { Version = 3, Seed = new { Source = typeof(CatalogSeedV2).FullName } }
        }, connection, type: type);
        var request = Request.Parse(["plan", "--config", db.Config, "--assembly", typeof(CatalogRow).Assembly.Location]);
        var deployment = Deployment.Load(request);
        var adapter = Assert.IsAssignableFrom<ServerAdapter>(deployment.Adapter);
        Assert.Equal(type, adapter.Type.ToString());
        Assert.Equal(atomic, adapter.Atomic);
        Assert.False(adapter.CanRehearse);
        using var unopened = adapter.OpenConnection();
        Assert.Equal(driver, unopened.GetType().Name);
        Assert.Equal(ConnectionState.Closed, unopened.State);
        Assert.All(deployment.Migrations, step => Assert.Equal(adapter.Type, Assert.Single(step.Models).Provider));
        var session = new ReadOnlySession();
        var report = Migrator.Execute(session, deployment, request, false, TestContext.Current.CancellationToken);
        Assert.All(report.Steps, step => Assert.Equal("listed", step.State));
        Assert.Equal("catalog.note", Assert.Single(report.Steps[1].AddedColumns));
        Assert.Equal("InsertOnly", report.Steps[2].SeedMode);
        Assert.Null(report.Steps[2].ChangedRows);
        Assert.Equal("metadata", report.PlanMode);
        Assert.Equal(0, report.CurrentVersion);
        Assert.Throws<InputError>(() => Deployment.Load(request with { Command = "apply", Create = true }));
        Assert.Throws<InputError>(() => Deployment.Load(request with { Command = "apply", AllowNonAtomic = atomic }));
        Assert.Equal(adapter.Type, Deployment.Load(request with { Command = "apply", AllowNonAtomic = !atomic }).Adapter.Type);
    }

    [Fact]
    public void HistoryPrefixRejectsIncompleteNonTransactionalVersions()
    {
        using var db = new DeploymentFixture();
        db.Configure("CREATE TABLE orders(id int);");
        var deployment = Deployment.Load(Request.Parse(["status", "--config", db.Config]));
        var step = Assert.Single(deployment.Migrations);
        using var rows = new DataTable { Locale = CultureInfo.InvariantCulture };
        rows.Columns.Add("version", typeof(long));
        foreach (var name in new[] { "source", "script", "digest", "stamp" })
        {
            rows.Columns.Add(name, typeof(string));
        }

        rows.Rows.Add(step.Version, "Main", step.Script, step.Checksum, DBNull.Value);
        using var reader = rows.CreateDataReader();
        var error = Assert.Throws<HistoryError>(() => Migrator.CheckPrefix(reader, deployment));
        Assert.Contains("未完成", error.Message);
    }

    [Theory]
    [InlineData("PostgreSQL", "Host=localhost;Database=demo;Search Path=other")]
    [InlineData("Kdbndp", "Host=localhost;Database=demo;Search Path=dbo,public")]
    [InlineData("Kdbndp", "Host=localhost")]
    [InlineData("Kdbndp", "Host=localhost;Database=demo;Search Path=other")]
    [InlineData("PostgreSQL", "Host=localhost")]
    [InlineData("SqlServer", "Server=localhost")]
    [InlineData("MySql", "Server=localhost")]
    [InlineData("Oracle", "Data Source=localhost:1521/demo")]
    [InlineData("NoSuchDriver", "Password=never-report-this")]
    public void InvalidTargetsAreRejectedBeforeConnection(string type, string connection)
    {
        using var db = new DeploymentFixture();
        db.Write("a.sql", "SELECT 1");
        db.ConfigureSource(new[] { new { Version = 1, Script = "a.sql" } }, connection, type: type);
        var error = db.Invoke(2, "plan");
        Assert.DoesNotContain("never-report-this", error.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("SELECT 1; COMMIT;")]
    [InlineData("USE other;")]
    [InlineData("SELECT 1; END TRANSACTION;")]
    [InlineData("SET search_path = other;")]
    [InlineData("DELETE FROM __ZSTACK_MIGRATIONS")]
    [InlineData("SELECT 1;\nGO\n")]
    [InlineData("START TRANSACTION;")]
    [InlineData("SELECT RELEASE_LOCK('x')")]
    public void ServerControlStatementsCannotReachTheDriver(string sql)
    {
        using var db = new DeploymentFixture();
        db.Write("a.sql", sql);
        foreach (var type in new[] { "PostgreSQL", "Kdbndp" })
        {
            db.ConfigureSource(new[] { new { Version = 1, Script = "a.sql" } },
                "Host=localhost;Database=demo", type: type);
            db.Invoke(2, "plan");
        }
    }

    [Fact]
    public void ConnectionEnvironmentAppliesOnlyToSelectedSourceAndNeverFallsBack()
    {
        using var db = new DeploymentFixture();
        db.Configure("CREATE TABLE orders(id int);");
        var key = "ZSTACK_TEST_" + Guid.NewGuid().ToString("N");
        db.Invoke(2, "apply", "--connection-env", key, "--create");
        try
        {
            Environment.SetEnvironmentVariable(key, "Data Source=other.db;Mode=ReadWrite");
            db.Run("apply", "--connection-env", key, "--create");
            Assert.True(File.Exists(Path.Combine(db.Root, "other.db")));
            Assert.False(File.Exists(db.Database));
            Environment.SetEnvironmentVariable(key, "Password=sentinel-password;Data Source=other.db");
            var error = db.Invoke(2, "plan", "--connection-env", key);
            Assert.DoesNotContain("sentinel-password", error.GetProperty("message").GetString());
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, null);
        }
    }

    private sealed class ReadOnlySession : IDeploymentSession
    {
        public List<string> Check(Deployment deployment) => [];
        public void CreateHistory() => throw new InvalidOperationException();
        public (long? Changed, string AppliedUtc) Apply(string source, Migration step, CancellationToken token) =>
            throw new InvalidOperationException();
    }
}
