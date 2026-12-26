using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SqlSugar;

namespace ZStack.SqlSugar.Tests;

public sealed class RegistrationTests : IDisposable
{
    private readonly DatabaseFixture _db = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SingleMissingIdBecomesMainAndRuntimeUsesStartupSnapshot()
    {
        var builder = _db.CreateBuilder([null]);
        var services = builder.Services;
        var count = services.Count;
        services.AddZStackSqlSugar(builder.Configuration.GetRequiredSection("DbConnection"));
        Assert.Equal(count, services.Count);
        Assert.Throws<InvalidOperationException>(() =>
            services.AddZStackSqlSugar(builder.Configuration.GetSection("Other")));
        Assert.Throws<InvalidOperationException>(() =>
            services.AddZStackSqlSugar(new ConfigurationManager().GetSection("DbConnection")));

        using var host = builder.Build();
        await host.StartAsync(Token);
        builder.Configuration["DbConnection:CommandTimeOut"] = "8";

        var options = host.Services.GetRequiredService<IOptions<DbConnectionOptions>>().Value;
        Assert.Equal("Main", Assert.Single(options.ConnectionConfigs).ConfigId);
        Assert.Equal(17, options.CommandTimeOut);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISqlSugarService>();
        var client = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        Assert.Same(client, service.Get());
        Assert.Same(client, service.Get("Main"));
        Assert.True(service.Contains());
        Assert.False(service.Contains("main"));
        Assert.False(service.TryGet("missing", out var missing));
        Assert.Null(missing);
        Assert.Equal(17, client.Ado.CommandTimeOut);
        Assert.False(File.Exists(_db.FileName("Main")));
        await host.StopAsync(Token);
    }

    [Theory]
    [InlineData("Main", "Main")]
    [InlineData("Main", "main")]
    [InlineData("A", "a")]
    [InlineData("A", null)]
    [InlineData(null, "B")]
    [InlineData("A", " B")]
    public async Task AmbiguousSourceNamesFailBeforeFirstUse(string? first, string? second)
    {
        var builder = _db.CreateBuilder(first, second);
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(Token));
        Assert.Contains("ConfigId", error.Message);
        Assert.DoesNotContain(_db.Connection("A"), error.ToString());
    }

    [Fact]
    public async Task ValidationSeesApplicationPostConfigureChanges()
    {
        var builder = _db.CreateBuilder("Main");
        builder.Services.PostConfigure<DbConnectionOptions>(options => options.CommandTimeOut = -1);
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(Token));
        Assert.Contains("CommandTimeOut", error.Message);
    }

    [Fact]
    public async Task EmptyListFailsOnHostStart()
    {
        using var host = _db.CreateBuilder().Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(Token));
        Assert.Contains("ConnectionConfigs", error.Message);
    }

    [Theory]
    [InlineData("CommandTimeOut", "0")]
    [InlineData("CommandTimeOut", "synthetic-private-value")]
    [InlineData("ConnectionConfigs:0:DbType", "9999")]
    [InlineData("ConnectionConfigs:0:DbType", "synthetic-private-value")]
    [InlineData("ConnectionConfigs:0:ConnectionString", "  ")]
    [InlineData("ConnectionConfigs:0:ConnectionString", "synthetic-private-value")]
    [InlineData("ConnectionConfigs:0:ConnectionString", "Data Source=synthetic-private-value;Mode=ReadWriteCreate")]
    [InlineData("ConnectionConfigs:0:AopSettings:SlowSqlTime", "0")]
    [InlineData("ConnectionConfigs:0:AopSettings:SlowSqlTime", "-1")]
    [InlineData("ConnectionConfigs:0:AopSettings:CreateTimeFields:0", " CreatedAt")]
    [InlineData("ConnectionConfigs:0:AopSettings:UpdateTimeFields:0", "Updated At")]
    [InlineData("ConnectionConfigs:0:AopSettings:EnableSqlLog", "true")]
    [InlineData("ConnectionConfigs:0:SeedSettings:EnableInitSeed", "true")]
    [InlineData("ConnectionConfigs:0:DbSettings:EnableInitDb", "true")]
    [InlineData("ConnectionConfigs:0:TableSettings:EnableInitTable", "true")]
    public async Task InvalidOrObsoleteSettingsFailWithoutEchoingValues(string key, string value)
    {
        var builder = _db.CreateBuilder("Main");
        builder.Configuration[$"DbConnection:{key}"] = value;
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(Token));
        Assert.Contains("DbConnection", error.Message);
        Assert.DoesNotContain("synthetic-private-value", error.ToString());
        Assert.False(File.Exists(_db.FileName("Main")));
    }

    [Theory]
    [InlineData("CreateTimeFields", 1)]
    [InlineData("UpdateTimeFields", 0)]
    public async Task DuplicateOrConflictingAuditFieldNamesFailBeforeConnecting(string list, int index)
    {
        var builder = _db.CreateBuilder("Main");
        const string path = "DbConnection:ConnectionConfigs:0:AopSettings";
        builder.Configuration[$"{path}:CreateTimeFields:0"] = "CreatedAt";
        builder.Configuration[$"{path}:{list}:{index}"] = "CreatedAt";
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(Token));
        Assert.Contains("AopSettings", error.Message);
        Assert.False(File.Exists(_db.FileName("Main")));
    }

    [Fact]
    public async Task BareServiceCollectionPreservesExistingDefaultAndExplicitKey()
    {
        using var configuration = new ConfigurationManager();
        configuration["DbConnection:ConnectionConfigs:0:DbType"] = "Sqlite";
        configuration["DbConnection:ConnectionConfigs:0:ConnectionString"] = "Data Source=:memory:";
        var services = new ServiceCollection();
        using var custom = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = "Data Source=:memory:"
        });
        services.AddSingleton<ISqlSugarClient>(custom);
        services.AddKeyedSingleton<ISqlSugarClient>("custom", custom);
        services.AddZStackSqlSugar(configuration.GetRequiredSection("DbConnection"));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        await using var scope = provider.CreateAsyncScope();
        Assert.Same(custom, scope.ServiceProvider.GetRequiredKeyedService<ISqlSugarClient>("custom"));
        Assert.Same(custom, scope.ServiceProvider.GetRequiredService<ISqlSugarService>().Get());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ISqlSugarService>());
    }

    public void Dispose() => _db.Dispose();
}
