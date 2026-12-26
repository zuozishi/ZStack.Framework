using System.Data.Common;
using System.Net;
using System.Text.RegularExpressions;
using Kdbndp;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MySqlConnector;
using Npgsql;
using Oracle.ManagedDataAccess.Client;
using StackExchange.Redis;
using ZStack.Ids;
using ZStack.Ids.Redis;

namespace ZStack.SqlSugar.IntegrationTests;

// 默认只用进程私有的 SQLite 文件。服务端联调必须显式提供两套独立测试连接。
public sealed class RuntimeDatabase : IAsyncLifetime
{
    private readonly TestDirectory _files = new();
    private IHost? _host;
    public string Engine { get; } = Environment.GetEnvironmentVariable("ZSTACK_RUNTIME_PROVIDER") ?? "Sqlite";
    public IServiceProvider Services => _host!.Services;

    public async ValueTask InitializeAsync()
    {
        var engine = Engine;
        var main = Target(engine, "Main");
        var sales = Target(engine, "Sales");
        if (main.Identity.Equals(sales.Identity, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("主库与租户库必须分别提供独立的专用测试库。");
        }

        if (Environment.GetEnvironmentVariable("ZSTACK_RUNTIME_CHECK_DEPLOYMENT") == "1")
        {
            main.CheckDeployment();
        }

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ContentRootPath = _files.Path
        });
        var section = builder.Configuration.GetSection("DbConnection");
        var i = 0;
        foreach (var (id, target) in new[] { ("Main", main), ("Sales", sales) })
        {
            // 仅准备独立测试表，重名即失败。运行库的启动、查询均不承担 DDL。
            target.Prepare(id);
            var source = section.GetSection($"ConnectionConfigs:{i++}");
            source["ConfigId"] = id;
            source["ConnectionString"] = target.Connection;
            source["DbType"] = engine;
            source["AopSettings:EnableIdAutoFill"] = "true";
            source["AopSettings:CreateTimeFields:0"] = "CreatedUtc";
            source["AopSettings:UpdateTimeFields:0"] = "UpdatedUtc";
        }

        var redis = Environment.GetEnvironmentVariable("ZSTACK_TEST_REDIS");
        if (string.IsNullOrWhiteSpace(redis))
        {
            builder.Services.AddZStackIds(workerId: 17);
        }
        else
        {
            if (!IPEndPoint.TryParse(redis, out var endpoint) || !IPAddress.IsLoopback(endpoint.Address) ||
                endpoint.Port == 0)
            {
                throw new InvalidOperationException("Redis 集成测试仅允许临时回环端口。");
            }

            builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redis));
            builder.Services.AddZStackRedisIds(o => o.KeyPrefix = $"zstack:runtime:{Guid.NewGuid():N}");
        }

        builder.Services.AddScoped<SqlSugarLongIdGenerator>(sp =>
        {
            var generator = sp.GetRequiredService<IIdGenerator>();
            return _ => generator.NextId();
        });
        builder.Services.AddScoped<SqlSugarEntityAudit>(_ => (source, _, field) =>
        {
            if (field.EntityColumnInfo.PropertyName == nameof(Order.AuditedBy))
            {
                field.SetValue(source);
            }
        });
        builder.Services.AddZStackSqlSugar(section);
        _host = builder.Build();
        await _host.StartAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_host is not null)
            {
                await _host.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            _host?.Dispose();
            _files.Dispose();
        }
    }

    private TargetDatabase Target(string engine, string name)
    {
        if (engine == "Sqlite")
        {
            var sqlite = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_files.Path, name + ".db"),
                Pooling = false
            };
            return new(name, sqlite.ConnectionString, () => new SqliteConnection(sqlite.ConnectionString),
                "integer", "datetime");
        }

        var input = Environment.GetEnvironmentVariable($"ZSTACK_RUNTIME_{name.ToUpperInvariant()}");
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new InvalidOperationException("服务端测试需要 ZSTACK_RUNTIME_MAIN 和 ZSTACK_RUNTIME_SALES。");
        }

        try
        {
            switch (engine)
            {
                case "Kdbndp":
                    var kes = new KdbndpConnectionStringBuilder(input) { Pooling = false };
                    if (string.IsNullOrWhiteSpace(kes.SearchPath))
                    {
                        kes.SearchPath = "public";
                    }
                    if (kes.SearchPath is not ("public" or "dbo"))
                    {
                        throw new InvalidOperationException("金仓联调仅支持 public 或 dbo 架构。");
                    }
                    return new(ValidateName(kes.Database), kes.ConnectionString,
                        () => new KdbndpConnection(kes.ConnectionString), "bigint", "timestamp without time zone");
                case "PostgreSQL":
                    var pg = new NpgsqlConnectionStringBuilder(input) { Pooling = false, SearchPath = "public" };
                    return new(ValidateName(pg.Database), pg.ConnectionString,
                        () => new NpgsqlConnection(pg.ConnectionString), "bigint", "timestamptz");
                case "MySql":
                    var my = new MySqlConnectionStringBuilder(input) { Pooling = false };
                    return new(ValidateName(my.Database), my.ConnectionString,
                        () => new MySqlConnection(my.ConnectionString), "bigint", "datetime(6)");
                case "SqlServer":
                    var ms = new SqlConnectionStringBuilder(input) { Pooling = false };
                    if (ms.AttachDBFilename.Length != 0)
                    {
                        throw new InvalidOperationException("测试禁止附加文件。");
                    }
                    return new(ValidateName(ms.InitialCatalog), ms.ConnectionString,
                        () => new SqlConnection(ms.ConnectionString), "bigint", "datetime2(6)");
                case "Oracle":
                    var ora = new OracleConnectionStringBuilder(input) { Pooling = false };
                    return new(ValidateName(ora.UserID), ora.ConnectionString,
                        () => new OracleConnection(ora.ConnectionString), "number(19)", "timestamp(6)");
                default:
                    throw new InvalidOperationException("无效的联调引擎。");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidOperationException("测试连接字符串无法解析。");
        }
    }

    private static string ValidateName(string? name) =>
        name is not null && Regex.IsMatch(name, @"\Azstack_test_[a-z0-9_]+\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            ? name : throw new InvalidOperationException("仅允许 zstack_test_ 开头的专用测试库或 Oracle 测试用户。");

    private sealed class TargetDatabase(string id, string connection, Func<DbConnection> open, string key, string stamp)
    {
        public string Identity => id;
        public string Connection => connection;

        public void CheckDeployment()
        {
            using var db = open();
            using var command = db.CreateCommand();
            db.Open();
            command.CommandText = "SELECT id, label, note FROM products ORDER BY id";
            using var reader = command.ExecuteReader();
            foreach (var (expected, label, note) in new[] { (1, "hardware", "updated"), (2, "software", "new") })
            {
                Assert.True(reader.Read());
                Assert.Equal(expected, reader.GetInt32(0));
                Assert.Equal(label, reader.GetString(1));
                Assert.Equal(note, reader.GetString(2));
            }

            Assert.False(reader.Read());
        }

        public void Prepare(string source)
        {
            using var db = open();
            using var command = db.CreateCommand();
            db.Open();
            command.CommandText = $"""
                CREATE TABLE zstack_it_orders (
                    id {key} PRIMARY KEY,
                    label varchar(96) NOT NULL,
                    amount decimal(18,4) NOT NULL,
                    created_utc {stamp} NULL,
                    updated_utc {stamp} NULL,
                    audited_by varchar(40) NULL
                )
                """;
            command.ExecuteNonQuery();
            command.CommandText = $"INSERT INTO zstack_it_orders (id, label, amount) VALUES (1, '{source}', 1.25)";
            command.ExecuteNonQuery();
        }
    }
}
