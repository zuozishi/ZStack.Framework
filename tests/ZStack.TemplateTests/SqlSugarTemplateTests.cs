using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static ZStack.TemplateTests.TemplatePackages;

namespace ZStack.TemplateTests;

public sealed partial class TemplateTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishedSqlSugarTemplateReadsFromInMemorySqlite(bool web)
    {
        var name = web ? "Database.Api" : "Database.Import";
        var directory = await packages.GenerateAsync(web ? "zstack-webapi" : "zstack-console", name, false,
            web ? ["--sqlsugar-provider", "sqlite"] : ["--sqlsugar"]);
        CheckDatabaseDriver(directory, web, "Microsoft.Data.Sqlite");
        if (web)
        {
            await RunGeneratedTestsAsync(directory, name, "OrderDatabaseIsRegistered");
        }

        var output = Path.Combine(directory, "published");
        await packages.Dotnet.RunAsync(directory, "publish", web ? "src" : ".", "-c", "Release", "--no-restore", "-o", output);
        var app = Path.Combine(output, name + ".dll");
        var missing = Path.Combine(output, "private-value.db");
        var connection = $"Data Source={missing};Mode=ReadOnly";
        if (!web)
        {
            var log = await packages.Dotnet.RunAsync(directory, app);
            Assert.Contains("SqlSugar | provider=Sqlite value=1", log);
            await CheckInvalidDatabaseConnectionAsync(directory, app);
            var failed = await packages.Dotnet.RunAsync(directory, 1, app, $"--ConnectionStrings:Orders={connection}");
            Assert.Contains("ConnectionStrings__Orders", failed);
            Assert.DoesNotContain("private-value", failed);
            Assert.False(File.Exists(missing));
            return;
        }

        const string route = "/api/examples/sqlsugar";
        await packages.Dotnet.WithServerAsync(app, async client =>
        {
            using var response = await client.GetAsync(route, Token);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        });
        await packages.Dotnet.WithServerAsync(app, async client =>
        {
            var result = await client.GetFromJsonAsync<JsonElement>(route, Token);
            Assert.Equal("Sqlite", result.GetProperty("provider").GetString());
            Assert.Equal(1, result.GetProperty("value").GetInt32());
        }, "--environment=Development");
        var settings = new Dictionary<string, string> { ["ConnectionStrings__Orders"] = connection };
        await packages.Dotnet.WithServerEnvironmentAsync(app, settings, async client =>
        {
            using var response = await client.GetAsync(route, Token);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.DoesNotContain("private-value", await response.Content.ReadAsStringAsync(Token));
            Assert.False(File.Exists(missing));
        }, "--environment=Development");
    }

    [Theory]
    [InlineData("postgresql", "PostgreSQL", "Npgsql")]
    [InlineData("mysql", "MySql", "MySqlConnector")]
    [InlineData("sqlserver", "SqlServer", "Microsoft.Data.SqlClient")]
    [InlineData("oracle", "Oracle", "Oracle.ManagedDataAccess.Core")]
    [InlineData("kingbase", "Kdbndp", "SqlSugarCore.Kdbndp")]
    public async Task SqlSugarServerTemplatesRequireTheSelectedDriverAndAConnection(
        string provider, string dbType, string driver)
    {
        foreach (var web in new[] { false, true })
        {
            var name = (web ? "Database.Api." : "Database.Import.") + dbType;
            var directory = await packages.GenerateAsync(web ? "zstack-webapi" : "zstack-console", name, false,
                "--sqlsugar-provider", provider);
            CheckDatabaseDriver(directory, web, driver);
            var source = web ? Path.Combine(directory, "src") : directory;
            var code = await File.ReadAllTextAsync(Path.Combine(source, "OrderDatabase.cs"), Token);
            Assert.Contains($"DbType.{dbType};", code);
            Assert.DoesNotContain(":memory:", code);
            Assert.Contains(provider == "oracle" ? "\"SELECT 1 FROM DUAL\"" : "\"SELECT 1\"", code);

            if (web)
            {
                await RunGeneratedTestsAsync(directory, name, "OrderDatabaseIsRegistered");
            }
            else
            {
                await packages.Dotnet.RunAsync(directory, "build", "-c", "Release", "--no-restore");
                var app = Path.Combine(directory, "bin", "Release", Framework, name + ".dll");
                var failed = await packages.Dotnet.RunAsync(directory, 1, app);
                Assert.Contains("ConnectionStrings__Orders", failed);
                Assert.DoesNotContain("OrderDatabaseException", failed);
                Assert.DoesNotContain("OrderConfigurationException", failed);
                await CheckInvalidDatabaseConnectionAsync(directory, app);
            }
        }
    }

    private async Task CheckInvalidDatabaseConnectionAsync(string directory, string app)
    {
        var error = await packages.Dotnet.RunAsync(directory, 1, app, "--ConnectionStrings:Orders=private-value=offline");
        Assert.Contains("ConnectionStrings__Orders", error);
        Assert.DoesNotContain("private-value", error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OrderDatabaseException", error);
        Assert.DoesNotContain("OrderConfigurationException", error);
    }

    private void CheckDatabaseDriver(string directory, bool web, string selected)
    {
        var source = web ? Path.Combine(directory, "src") : directory;
        packages.CheckReferences(source, web ? "ZStack.AspNetCore" : "ZStack.Configuration", "ZStack.SqlSugar");
        using var assets = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(source, "obj", "project.assets.json")));
        var direct = assets.RootElement.GetProperty("project").GetProperty("frameworks")
            .GetProperty(Framework).GetProperty("dependencies");
        var target = assets.RootElement.GetProperty("targets").GetProperty(Framework);
        var packagesByName = target.EnumerateObject().ToDictionary(p => p.Name.Split('/')[0], p => p.Value);
        // SqlSugarCoreNoDrive 当前经 SystemCommon 间接依赖 SqlClient。直接引用仍须匹配生成选项。
        const string sqlClient = "Microsoft.Data.SqlClient";
        var indirectSqlClient = packagesByName.TryGetValue("SystemCommon", out var common)
            && common.TryGetProperty("dependencies", out var dependencies) && dependencies.TryGetProperty(sqlClient, out _);
        foreach (var driver in new[] { "Microsoft.Data.Sqlite", "Npgsql", "MySqlConnector", sqlClient,
            "Oracle.ManagedDataAccess.Core", "SqlSugarCore.Kdbndp" })
        {
            Assert.Equal(driver == selected, direct.TryGetProperty(driver, out _));
            Assert.Equal(driver == selected || driver == sqlClient && indirectSqlClient, packagesByName.ContainsKey(driver));
        }
    }
}
