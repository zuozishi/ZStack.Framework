using Microsoft.Data.Sqlite;

namespace ZStack.Database.Deploy.Tests;

public sealed class IntegrityTests
{
    private const string Table = "CREATE TABLE inventory (id INTEGER PRIMARY KEY, qty INTEGER);";
    private const string Seed = "INSERT INTO inventory VALUES(1, 20);";

    [Fact]
    public void NewDatabaseIsOnlyPublishedAfterTheLastSuccessfulStep()
    {
        using var db = new DeploymentFixture();
        db.Configure(Table, Seed, Seed);
        db.Run("status");
        db.Invoke(5, "plan");
        db.Invoke(5, "apply", "--create");
        Assert.False(File.Exists(db.Database));
        Assert.Empty(Directory.GetFiles(db.Root, ".zstack-*"));
        db.Run("apply", "--to", "2", "--create");
        Assert.Equal(20L, db.Scalar("SELECT qty FROM inventory"));
    }

    [Theory]
    [InlineData("INSERT INTO inventory VALUES(1, 30);")]
    [InlineData("INSERT OR ROLLBACK INTO inventory VALUES(1, 30);")]
    [InlineData("INSERT INTO missing VALUES('sensitive-literal');")]
    [InlineData("SELECT 1; COMMIT;")]
    [InlineData("SELECT 1; SELECT 2; INSERT INTO missing VALUES(0);")]
    [InlineData("UPDATE inventory SET qty=5 RETURNING id; INSERT INTO inventory VALUES(1, 30);")]
    [InlineData("COMMIT;")]
    [InlineData("END TRANSACTION;")]
    [InlineData("SAVEPOINT escape;")]
    [InlineData("ATTACH DATABASE ':memory:' AS another;")]
    [InlineData("PRAGMA foreign_keys=OFF;")]
    [InlineData("CREATE TEMP TABLE hidden(id);")]
    [InlineData("DROP TABLE __ZSTACK_MIGRATIONS;")]
    [InlineData("UPDATE main.__zstack_migrations SET source = 'sensitive-literal';")]
    [InlineData("ALTER TABLE __zstack_migrations RENAME TO old_history;")]
    public void FailedBatchRollsBackSchemaDataAndHistory(string failure)
    {
        using var db = new DeploymentFixture();
        db.Configure(Table + Seed, "CREATE TABLE other(c); UPDATE inventory SET qty=0;", failure);
        db.Run("apply", "--to", "1", "--create");
        db.Invoke(5, "plan");
        var error = db.Invoke(5, "apply");
        Assert.DoesNotContain("sensitive-literal", error.GetProperty("message").GetString());
        Assert.Null(db.Scalar("SELECT name FROM sqlite_schema WHERE name = 'other'"));
        Assert.Equal(20L, db.Scalar("SELECT qty FROM inventory"));
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
    }

    [Fact]
    public void ForeignKeyFailureAtCommitAlsoFailsPlan()
    {
        using var db = new DeploymentFixture();
        db.Configure(Table, """
            CREATE TABLE child (
                ref INTEGER REFERENCES inventory(id) DEFERRABLE INITIALLY DEFERRED
            );
            INSERT INTO child VALUES(99);
            """);
        db.Run("apply", "--to", "1", "--create");
        db.Invoke(5, "plan");
        db.Invoke(5, "apply");
        Assert.Null(db.Scalar("SELECT name FROM sqlite_schema WHERE name = 'child'"));
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
    }

    [Fact]
    public void ExistingDatabaseRejectsEditedRemovedOrRenamedHistory()
    {
        using var db = new DeploymentFixture();
        db.Configure(Table + "\r\n", Seed);
        db.Run("apply", "--create");
        db.Write("sql/1.sql", Table + "\n");
        db.Run("status");
        db.Write("sql/1.sql", Table + " -- changed");
        db.Invoke(3, "status");
        db.Invoke(3, "plan");
        db.Invoke(3, "apply");
        db.Configure(Table + "\n");
        db.Invoke(3, "apply");
        db.Write("other.sql", Table + "\n");
        db.ConfigureSource(new[] { new { Version = 1, Script = "other.sql" } });
        db.Invoke(3, "apply");
        db.ConfigureSource(new[] { new { Version = 1, Script = "sql/1.sql" } }, source: "Sales");
        db.Invoke(3, "apply", "--source", "Sales");
        Assert.Equal(2L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
    }

    [Theory]
    [InlineData("CREATE TABLE __zstack_migrations(version INTEGER);")]
    [InlineData("CREATE VIEW __zstack_migrations AS SELECT 1 AS version;")]
    public void UnrelatedObjectsWithTheReservedNameAreNotReused(string sql)
    {
        using var db = new DeploymentFixture();
        db.Configure(Table);
        using (var connection = db.Open(SqliteOpenMode.ReadWriteCreate))
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        db.Invoke(3, "status");
        db.Invoke(3, "apply");
        Assert.Null(db.Scalar("SELECT name FROM sqlite_schema WHERE name='inventory'"));
    }

    [Fact]
    public void CannotLeaveAPersistentTriggerThatChangesHistoryAfterDeployment()
    {
        using var db = new DeploymentFixture();
        db.Configure(Table, """
            CREATE TRIGGER reset_versions AFTER INSERT ON inventory BEGIN
                DELETE FROM __ZSTACK_MIGRATIONS;
            END;
            """);
        db.Run("apply", "--create", "--to", "1");
        db.Invoke(3, "plan");
        db.Invoke(3, "apply");
        Assert.Null(db.Scalar("SELECT name FROM sqlite_schema WHERE name='reset_versions'"));
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
    }

    [Fact]
    public void ShardListIsPartOfTheRecordedVersion()
    {
        using var db = new DeploymentFixture();
        db.Write("s.sql", "CREATE TABLE logs_{{shard}} (id INTEGER);");
        void Configure(params string[] suffixes) =>
            db.ConfigureSource(new[] { new { Version = 10, Script = "s.sql", Shards = suffixes } });
        Configure("a", "b");
        db.Run("apply", "--create");
        Configure("b", "a");
        db.Invoke(3, "plan");
        Configure("a", "b", "c");
        db.Invoke(3, "apply");
        Assert.Null(db.Scalar("SELECT name FROM sqlite_schema WHERE name='logs_c'"));
    }

    [Fact]
    public void OccupiedWriteLockTimesOutWithoutChangingHistory()
    {
        using var db = new DeploymentFixture();
        db.Configure(Table, Seed);
        db.Run("apply", "--create", "--to", "1");
        using (var connection = db.Open(SqliteOpenMode.ReadWrite))
        using (connection.BeginTransaction(deferred: false))
        {
            db.Invoke(4, "apply", "--timeout", "1");
        }

        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM inventory"));
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
        db.Run("apply");
    }

    [Fact]
    public void CancellationDuringAQueryRollsBackEarlierSteps()
    {
        using var db = new DeploymentFixture();
        db.Configure(Table, Seed, """
            WITH RECURSIVE numbers(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM numbers WHERE n < 100000000)
            SELECT SUM(n) FROM numbers;
            """);
        db.Run("apply", "--create", "--to", "1");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromMilliseconds(100));
        var code = Cli.Run(["apply", "--config", db.Config], TextWriter.Null, TextWriter.Null, stop.Token);
        Assert.Equal(130, code);
        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM inventory"));
        Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
    }
}
