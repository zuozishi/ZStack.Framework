using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using ZStack.Hangfire.PostgreSql;
using ZStack.Hangfire.Redis;

namespace ZStack.Hangfire.IntegrationTests;

public sealed class StorageRegistrationTests
{
    private const string Redis = "127.0.0.1:1,defaultDatabase=13";
    private const string Postgres = "Host=127.0.0.1;Port=1;Database=zstack_test_hangfire";

    [Theory]
    [InlineData("password=private-value")]
    [InlineData("127.0.0.1,defaultDatabase=-1")]
    [InlineData("127.0.0.1,private-value=invalid")]
    public void Rejects_invalid_redis_addresses_without_echoing_credentials(string input)
    {
        var services = new ServiceCollection();
        var error = Assert.Throws<ArgumentException>(() => services.AddZStackHangfireRedis(input));
        Assert.DoesNotContain("private-value", error.ToString());
        Assert.Empty(services);
    }

    [Theory]
    [InlineData("Host=localhost;Password=private-value")]
    [InlineData("Database=test;Password=private-value")]
    [InlineData("Host=localhost;Database=test;Port=private-value")]
    public void Rejects_invalid_postgres_connections_without_echoing_credentials(string input)
    {
        var services = new ServiceCollection();
        var error = Assert.Throws<ArgumentException>(() => services.AddZStackHangfirePostgreSql(input));
        Assert.DoesNotContain("private-value", error.ToString());
        Assert.Empty(services);
    }

    [Fact]
    public void Redis_uses_the_configured_db_and_a_private_connection()
    {
        var services = new ServiceCollection();
        var configured = false;
        services.AddZStackHangfireRedis(Redis, configure: options =>
        {
            configured = true;
            Assert.Equal(13, options.Db);
            options.Prefix = " ";
        });
        using var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<IConnectionMultiplexer>());
        Assert.False(configured);
        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<JobStorage>());
        Assert.Contains("Prefix", error.Message);
        Assert.True(configured);
    }

    [Theory]
    [InlineData("other.jobs")]
    [InlineData("bad\"schema")]
    [InlineData("重复字符重复字符重复字符重复字符重复字符重复字符")]
    public void Postgres_defaults_to_existing_tables_and_validates_schema_before_connecting(string schema)
    {
        using var provider = new ServiceCollection().AddZStackHangfirePostgreSql(Postgres, configure: options =>
        {
            Assert.False(options.PrepareSchemaIfNecessary);
            options.SchemaName = schema;
        }).BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<JobStorage>());
        Assert.Contains("SchemaName", error.Message);
    }

    [Fact]
    public void Storage_registration_is_exclusive_in_both_orders()
    {
        var pg = new ServiceCollection().AddZStackHangfirePostgreSql(Postgres);
        var count = pg.Count;
        Assert.Throws<InvalidOperationException>(() => pg.AddZStackHangfireRedis(Redis));
        Assert.Equal(count, pg.Count);
        var redis = new ServiceCollection().AddZStackHangfireRedis(Redis);
        Assert.Throws<InvalidOperationException>(() => redis.AddZStackHangfirePostgreSql(Postgres));
    }
}
