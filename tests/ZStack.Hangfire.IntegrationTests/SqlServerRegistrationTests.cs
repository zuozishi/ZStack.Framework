using Hangfire;
using Hangfire.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ZStack.Hangfire.SqlServer;

namespace ZStack.Hangfire.IntegrationTests;

public sealed class SqlServerRegistrationTests
{
    private const string Connection = "Server=127.0.0.1,1;Database=zstack_test_hangfire;Integrated Security=true";

    [Fact]
    public void Registration_is_lazy_and_isolates_storage_per_host()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Hangfire:RetryAttempts"] = "3"
        }).Build();
        var created = new List<SqlServerStorageOptions>();
        services.AddZStackHangfireSqlServer(Connection, configuration.GetSection("Hangfire"), options =>
        {
            Assert.False(options.PrepareSchemaIfNecessary);
            Assert.Equal("HangFire", options.SchemaName);
            Assert.Same(SqlClientFactory.Instance, options.SqlClientFactory);
            options.TryAutoDetectSchemaDependentOptions = false; // 离线检查只创建存储，不探测数据库。
            created.Add(options);
        });
        using var first = services.BuildServiceProvider();
        using var second = services.BuildServiceProvider();
        Assert.Empty(created);
        var storage = Assert.IsType<SqlServerStorage>(first.GetRequiredService<JobStorage>());
        Assert.Same(storage, first.GetRequiredService<IBackgroundJobClientV2>().Storage);
        Assert.Same(storage, first.GetRequiredService<IRecurringJobManagerV2>().Storage);
        Assert.Equal(3, first.GetRequiredService<IOptions<HangfireOptions>>().Value.RetryAttempts);
        Assert.Single(created);
        Assert.NotSame(storage, second.GetRequiredService<JobStorage>());
        Assert.Equal(2, created.Count);
        Assert.NotSame(created[0], created[1]);
    }

    [Fact]
    public void Cannot_register_two_storages()
    {
        var services = new ServiceCollection().AddZStackHangfireSqlServer(Connection);
        Assert.Throws<InvalidOperationException>(() => services.AddZStackHangfireSqlServer(Connection));
        Assert.Throws<InvalidOperationException>(() => services.AddZStackHangfire(_ => throw new NotSupportedException()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Server=localhost;Password=private-value")]
    [InlineData("Database=test;Password=private-value")]
    [InlineData("Server=localhost;Database=test;Connect Timeout=private-value")]
    [InlineData("Server=localhost;Database=test;private-value=invalid")]
    public void Invalid_connection_is_rejected_without_echoing_input(string connection)
    {
        var services = new ServiceCollection();
        var error = Assert.Throws<ArgumentException>(() => services.AddZStackHangfireSqlServer(connection));
        Assert.DoesNotContain("private-value", error.ToString());
        Assert.Empty(services);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a.b")]
    [InlineData("bad]name")]
    [InlineData("bad'name")]
    public void Invalid_schema_is_rejected_before_initialization(string schema)
    {
        using var provider = new ServiceCollection().AddZStackHangfireSqlServer(Connection, configure: options =>
        {
            options.SchemaName = schema;
            options.PrepareSchemaIfNecessary = true;
        }).BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<JobStorage>());
        Assert.Contains("SchemaName", error.Message);
    }
}
