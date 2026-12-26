using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ZStack.Configuration.Tests;

public sealed class DirectoryDefaultsTests : IDisposable
{
    private readonly TestDirectory _files = new();

    private HostApplicationBuilder CreateBuilder(string environment = "Test") =>
        Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = _files.Path,
            EnvironmentName = environment,
            DisableDefaults = true
        });

    [Fact]
    public void LoadsOnlyTopLevelFilesAndTheCurrentEnvironment()
    {
        _files.Write("Configuration/defaults/data.source.INI", "[Import]\nBatchSize=50\nFormat=csv");
        _files.Write("Configuration/defaults/list.json", """{"Items":["a","b"]}""");
        _files.Write("Configuration/defaults/import.schema.json", "not configuration");
        _files.Write("Configuration/defaults/nested/other.json", "not configuration");
        _files.Write("Configuration/environments/Test/import.json", """{"import":{"batchsize":100}}""");
        _files.Write("Configuration/environments/Other/import.json", "not configuration");

        var builder = CreateBuilder();
        builder.AddZStackDirectoryDefaults();

        Assert.Equal("100", builder.Configuration["Import:BatchSize"]);
        Assert.Equal("csv", builder.Configuration["Import:Format"]);
        Assert.Equal("b", builder.Configuration["Items:1"]);
    }

    [Fact]
    public void PreservesExistingProvidersExplicitNullAndRuntimeWrites()
    {
        _files.Write("Configuration/defaults/probe.ini", """
            [Probe]
            FromFile=directory
            FromEnv=directory
            FromArgs=directory
            FromCode=directory
            Null=directory
            Later=directory
            """);
        var builder = CreateBuilder();
        var config = builder.Configuration;
        config.AddJsonStream(new MemoryStream("""{"Probe":{"FromFile":"host"}}"""u8.ToArray()));

        var prefix = $"ZSTACK_{Guid.NewGuid():N}_";
        var key = prefix + "Probe__FromEnv";
        Environment.SetEnvironmentVariable(key, "env");
        try
        {
            config.AddEnvironmentVariables(prefix);
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, null);
        }

        config.AddCommandLine(["--Probe:FromArgs=cli"]);
        config.AddInMemoryCollection(new Dictionary<string, string?> { ["Probe:Null"] = null });
        config["Probe:FromCode"] = "program";
        builder.AddZStackDirectoryDefaults();
        config.AddInMemoryCollection(new Dictionary<string, string?> { ["Probe:Later"] = "later" });

        Assert.Equal("host", config["Probe:FromFile"]);
        Assert.Equal("env", config["Probe:FromEnv"]);
        Assert.Equal("cli", config["Probe:FromArgs"]);
        Assert.Equal("program", config["Probe:FromCode"]);
        Assert.Null(config["Probe:Null"]);
        Assert.Equal("later", config["Probe:Later"]);
    }

    [Fact]
    public void ArrayOverridesUseIndexesAndEmptyCollectionsDoNotEraseLowerLayers()
    {
        _files.Write("Configuration/defaults/values.json",
            """{"Topics":["a","b"],"Names":["keep"],"Flag":"enabled"}""");
        _files.Write("Configuration/environments/Test/values.json",
            """{"Topics":["override"],"Names":[],"Flag":null}""");
        var builder = CreateBuilder();
        builder.AddZStackDirectoryDefaults();

        Assert.Equal("override", builder.Configuration["Topics:0"]);
        Assert.Equal("b", builder.Configuration["Topics:1"]);
        Assert.Equal("keep", builder.Configuration["Names:0"]);
        Assert.Null(builder.Configuration["Flag"]);
    }

    [Fact]
    public void RegistrationIsIdempotentAndSnapshotIsLocalToEachBuilder()
    {
        _files.Write("settings/defaults/value.json", """{"Key":"a"}""");
        var a = CreateBuilder();
        var b = CreateBuilder();
        var before = a.Configuration.Sources.Count;
        a.AddZStackDirectoryDefaults("settings");
        _files.Write("settings/defaults/value.json", """{"Key":"b"}""");
        a.AddZStackDirectoryDefaults("./settings/");
        b.AddZStackDirectoryDefaults("settings");

        Assert.Equal(before + 1, a.Configuration.Sources.Count);
        Assert.Equal("a", a.Configuration["Key"]);
        Assert.Equal("b", b.Configuration["Key"]);
        Assert.Throws<InvalidOperationException>(() => a.AddZStackDirectoryDefaults("different"));
    }

    [Theory]
    [InlineData("defaults")]
    [InlineData("environments/Test")]
    public void DuplicateKeysFailAtomicallyWithBothFilesAndNoValues(string layer)
    {
        _files.Write("Configuration/defaults/common.ini", "First=1");
        _files.Write($"Configuration/{layer}/a.json", """{"Group":{"Key":"hidden-value"}}""");
        _files.Write($"Configuration/{layer}/b.ini", "[group]\nkey=hidden-value");
        var builder = CreateBuilder();
        var count = builder.Configuration.Sources.Count;

        var error = Assert.Throws<InvalidDataException>(() => builder.AddZStackDirectoryDefaults());

        Assert.Contains("a.json", error.Message);
        Assert.Contains("b.ini", error.Message);
        Assert.Contains("Group:Key", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hidden-value", error.ToString());
        Assert.Equal(count, builder.Configuration.Sources.Count);
        Assert.Null(builder.Configuration["First"]);

        _files.Write($"Configuration/{layer}/b.ini", "Fixed=true");
        builder.AddZStackDirectoryDefaults();
        Assert.Equal("true", builder.Configuration["Fixed"]);
    }

    [Theory]
    [InlineData("broken.ini", "raw-secret")]
    [InlineData("broken.json", "{raw-secret")]
    [InlineData("broken.json", """{"Key":"raw-secret","kEY":1}""")]
    public void ParserErrorsIdentifyFileWithoutLeakingData(string file, string content)
    {
        _files.Write("Configuration/defaults/" + file, content);
        var builder = CreateBuilder();
        var error = Assert.Throws<InvalidDataException>(() => builder.AddZStackDirectoryDefaults());
        Assert.Contains(file, error.Message);
        Assert.DoesNotContain("raw-secret", error.ToString());
    }

    [Fact]
    public void MissingDefaultsAndUnsupportedFormatsAreExplicitErrors()
    {
        var builder = CreateBuilder();
        Assert.Throws<DirectoryNotFoundException>(() => builder.AddZStackDirectoryDefaults());

        _files.Write("Configuration/defaults/old.yaml", "secret: hidden");
        var error = Assert.Throws<NotSupportedException>(() => builder.AddZStackDirectoryDefaults());
        Assert.Contains("old.yaml", error.Message);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../Other")]
    [InlineData("Production\\Other")]
    [InlineData("D:Other")]
    public void EnvironmentMustBeOneDirectoryName(string environment)
    {
        var builder = CreateBuilder();
        builder.Environment.EnvironmentName = environment;
        Assert.Throws<ArgumentException>(() => builder.AddZStackDirectoryDefaults());
    }

    [Fact]
    public async Task OptionsValidationFailsAtStartup()
    {
        _files.Write("Configuration/defaults/import.json", """{"Import":{"BatchSize":0}}""");
        var builder = CreateBuilder();
        builder.AddZStackDirectoryDefaults();
        builder.Services.AddOptions<ImportOptions>().BindConfiguration("Import")
            .Validate(o => o.BatchSize > 0, "Import:BatchSize").ValidateOnStart();
        using var host = builder.Build();

        var error = await Assert.ThrowsAsync<OptionsValidationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Import:BatchSize", error.Message);
    }

    private sealed class ImportOptions
    {
        public int BatchSize { get; set; }
    }

    public void Dispose() => _files.Dispose();
}
