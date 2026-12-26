using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SqlSugar;

namespace ZStack.SqlSugar.Tests;

internal sealed class DatabaseFixture : IDisposable
{
    private readonly TestDirectory _files = new();

    public string FileName(string name) => Path.Combine(_files.Path, $"{name}.db");

    public string Connection(string name) => new SqliteConnectionStringBuilder
    {
        DataSource = FileName(name),
        Pooling = false
    }.ToString();

    public void Seed(string name, string marker = "ready")
    {
        using var db = new SqliteConnection(Connection(name));
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE orders (id INTEGER PRIMARY KEY, label TEXT NOT NULL);
            INSERT INTO orders VALUES (1, $marker), (2, 'two'), (3, 'three');
            """;
        command.Parameters.AddWithValue("$marker", marker);
        command.ExecuteNonQuery();
    }

    public HostApplicationBuilder CreateBuilder(params string?[] ids)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ContentRootPath = _files.Path
        });
        var section = builder.Configuration.GetSection("DbConnection");
        section["CommandTimeOut"] = "17";
        for (var i = 0; i < ids.Length; i++)
        {
            var item = section.GetSection($"ConnectionConfigs:{i}");
            item["ConfigId"] = ids[i];
            item["DbType"] = "Sqlite";
            item["ConnectionString"] = Connection(ids[i] ?? "Main");
        }

        builder.Services.AddZStackSqlSugar(section);
        return builder;
    }

    public void Dispose() => _files.Dispose();
}

[SugarTable("orders")]
public sealed class OrderRow
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "label")]
    public string Label { get; set; } = "";
}
