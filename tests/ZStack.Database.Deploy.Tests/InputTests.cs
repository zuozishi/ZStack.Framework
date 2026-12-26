using System.Text.Json;

namespace ZStack.Database.Deploy.Tests;

public sealed class InputTests
{
    [Theory]
    [InlineData("apply")]
    [InlineData("plan --config")]
    [InlineData("drop --config db.json")]
    [InlineData("status --config db.json --create")]
    [InlineData("plan --config db.json --to 0")]
    [InlineData("plan --config db.json --timeout 3601")]
    [InlineData("apply --config db.json --source Main --source Sales")]
    [InlineData("apply --config db.json --create --create")]
    public void RejectsInvalidCommands(string arguments) =>
        Assert.Throws<InputError>(() => Request.Parse(arguments.Split(' ')));

    [Fact]
    public void HelpAndTextReportGiveANonWritingStartingPoint()
    {
        using var db = new DeploymentFixture();
        db.Configure("CREATE TABLE test(id);");
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(0, Cli.Run(["--help"], output, errors, token));
        Assert.Equal(0, Cli.Run(["plan", "--config", db.Config], output, errors, token));
        Assert.Contains("--create", output.ToString());
        Assert.Contains("planned", output.ToString());
        Assert.Empty(errors.ToString());
        Assert.False(File.Exists(db.Database));
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=file:app.db")]
    [InlineData("Data Source=app.db;Mode=Memory")]
    [InlineData("Data Source=app.db;Mode=ReadWriteCreate")]
    [InlineData("Data Source=app.db;Filename=other.db")]
    [InlineData("Data Source=app.db;Password=secret-123")]
    [InlineData("Data Source=app.db;VFS=custom")]
    [InlineData("UnknownSecret=secret-123")]
    [InlineData("")]
    public void InvalidConnectionIsRejectedWithoutPrintingSecrets(string connection)
    {
        using var db = new DeploymentFixture();
        db.Write("a.sql", "CREATE TABLE a(id);");
        db.ConfigureSource(new[] { new { Version = 1, Script = "a.sql" } }, connection);
        var error = db.Invoke(2, "apply", "--create");
        Assert.DoesNotContain("secret-123", error.GetProperty("message").GetString());
        Assert.Empty(Directory.GetFiles(db.Root, "*.db"));
    }

    [Fact]
    public void UnsupportedEngineAndReadonlyConnectionCannotWrite()
    {
        using var db = new DeploymentFixture();
        db.Write("a.sql", "CREATE TABLE a(id);");
        var steps = new[] { new { Version = 1, Script = "a.sql" } };
        db.ConfigureSource(steps, type: "MySql");
        db.Invoke(2, "apply", "--create");
        db.ConfigureSource(steps, "Data Source=app.db;Mode=ReadOnly");
        db.Run("plan");
        db.Invoke(2, "apply", "--create");
        Assert.False(File.Exists(db.Database));
    }

    [Theory]
    [InlineData("main")]
    [InlineData("Main")]
    [InlineData(null)]
    public void AmbiguousConnectionsAreRejectedEvenIfSelectedNameExists(string? other)
    {
        using var db = new DeploymentFixture();
        db.Write("a.sql", "CREATE TABLE a(id);");
        db.Write("db.json", JsonSerializer.Serialize(new
        {
            DbConnection = new
            {
                ConnectionConfigs = new[]
                {
                    new { ConfigId = (string?)"Main", DbType = "Sqlite", ConnectionString = "Data Source=app.db" },
                    new { ConfigId = other, DbType = "Sqlite", ConnectionString = "Data Source=other.db" }
                }
            },
            DatabaseDeployment = new { Main = new[] { new { Version = 1, Script = "a.sql" } } }
        }));
        db.Invoke(2, "apply", "--create");
        Assert.False(File.Exists(db.Database));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[null]")]
    [InlineData("[{\"Version\":0,\"Script\":\"a.sql\"}]")]
    [InlineData("[{\"Version\":1,\"Version\":2,\"Script\":\"a.sql\"}]")]
    [InlineData("[{\"Version\":1,\"Script\":\"a.sql\",\"Skip\":true}]")]
    [InlineData("[{\"Version\":1,\"Script\":\"a.sql\"},{\"Version\":1,\"Script\":\"a.sql\"}]")]
    [InlineData("[{\"Version\":2,\"Script\":\"a.sql\"},{\"Version\":1,\"Script\":\"a.sql\"}]")]
    [InlineData("[{\"Version\":1,\"Script\":\"missing.sql\"}]")]
    [InlineData("[{\"Version\":1,\"Script\":\"sub/../a.sql\"}]")]
    [InlineData("[{\"Version\":1,\"Script\":\"a.sql\",\"Shards\":[\"a\"]}]")]
    public void InvalidManifestFailsBeforeCreatingAFile(string json)
    {
        using var db = new DeploymentFixture();
        db.Write("sub/empty.sql", "");
        db.Write("a.sql", "CREATE TABLE a(id);");
        db.ConfigureSource(JsonSerializer.Deserialize<JsonElement>(json));
        db.Invoke(2, "apply", "--create");
        Assert.False(File.Exists(db.Database));
    }

    [Theory]
    [InlineData("")]
    [InlineData("x,X")]
    [InlineData("x;COMMIT")]
    [InlineData("a-b")]
    public void RejectsMissingDuplicatedOrUnsafeShardNames(string list)
    {
        using var db = new DeploymentFixture();
        db.Write("a.sql", "CREATE TABLE a_{{shard}}(id);");
        db.ConfigureSource(new[]
        {
            new { Version = 1, Script = "a.sql", Shards = list.Split(',', StringSplitOptions.RemoveEmptyEntries) }
        });
        db.Invoke(2, "apply", "--create");
        Assert.False(File.Exists(db.Database));
    }
}
