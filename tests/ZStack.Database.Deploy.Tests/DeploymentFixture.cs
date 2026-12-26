using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ZStack.Database.Deploy.Tests;

internal sealed class DeploymentFixture : IDisposable
{
    private readonly TestDirectory _files = new();

    public string Root => _files.Path;
    public string Config => Path.Combine(Root, "db.json");
    public string Database => Path.Combine(Root, "app.db");

    public void Write(string path, string contents) => _files.Write(path, contents);

    public void Configure(params string[] scripts)
    {
        var steps = scripts.Select((sql, index) =>
        {
            var step = new { Version = index + 1, Script = $"sql/{index + 1}.sql" };
            Write(step.Script, sql);
            return step;
        }).ToArray();
        ConfigureSource(steps);
    }

    public void ConfigureSource(object steps, string connection = "Data Source=app.db;Mode=ReadWrite",
        string? source = null, string type = "Sqlite")
    {
        Write("db.json", JsonSerializer.Serialize(new
        {
            DbConnection = new
            {
                ConnectionConfigs = new[] { new { ConfigId = source, DbType = type, ConnectionString = connection } }
            },
            DatabaseDeployment = new Dictionary<string, object> { [source ?? "Main"] = steps }
        }));
    }

    public JsonElement Run(string command, params string[] args) => Invoke(0, command, args);

    public JsonElement Invoke(int expected, string command, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = Cli.Run([command, "--config", Config, "--json", .. args],
            output, error, TestContext.Current.CancellationToken);
        Assert.True(expected == exit, $"期望退出码 {expected}，实际为 {exit}。{error}{output}");
        Assert.Empty((expected == 0 ? error : output).ToString());
        var result = JsonSerializer.Deserialize<JsonElement>((expected == 0 ? output : error).ToString());
        if (expected != 0)
        {
            Assert.Equal(expected, result.GetProperty("code").GetInt32());
            Assert.DoesNotContain(Root, result.GetProperty("message").GetString());
        }

        return result;
    }

    public SqliteConnection Open(SqliteOpenMode mode = SqliteOpenMode.ReadOnly)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Database,
            Mode = mode,
            Pooling = false
        }.ConnectionString);
        db.Open();
        return db;
    }

    public object? Scalar(string sql)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose() => _files.Dispose();
}
