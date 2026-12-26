using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace ZStack.Configuration.Yaml.Tests;

public sealed class YamlDirectoryDefaultsTests : IDisposable
{
    private readonly TestDirectory _files = new();

    private HostApplicationBuilder CreateBuilder() =>
        Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = _files.Path,
            EnvironmentName = "Test",
            DisableDefaults = true
        });

    [Fact]
    public void OptInReadsOnlyTopLevelFilesOfDefaultsAndTheCurrentEnvironment()
    {
        _files.Write("Configuration/defaults/import.settings.YaMl", """
            ---
            Import:
              Formats: [csv, json]
              Workers:
                - Name: first
                  Threads: 2
                - { Name: second, Threads: 3 }
            ...
            """);
        _files.Write("Configuration/defaults/other.json", """{"Import":{"Enabled":true}}""");
        _files.Write("Configuration/defaults/logging.ini", "[Log]\nLevel=Info");
        _files.Write("Configuration/defaults/bad.schema.json", "{invalid");
        _files.Write("Configuration/defaults/nested/bad.yaml", "bad: [");
        _files.Write("Configuration/environments/Test/overrides.YML", """
            import:
              formats: [xml]
              Workers: [{threads: 4}]
              Enabled: false
            Log: {Level: Debug}
            """);
        _files.Write("Configuration/environments/Other/bad.yaml", "bad: [");
        var builder = CreateBuilder();

        Assert.Throws<NotSupportedException>(() => builder.AddZStackDirectoryDefaults());
        builder.AddZStackDirectoryDefaultsWithYaml();

        var config = builder.Configuration;
        Assert.Equal(["xml", "json"], config.GetSection("Import:Formats").Get<string[]>() ?? []);
        Assert.Equal("first", config["Import:Workers:0:Name"]);
        Assert.Equal(4, config.GetValue<int>("Import:Workers:0:Threads"));
        Assert.Equal("second", config["Import:Workers:1:Name"]);
        Assert.Equal("3", config["Import:Workers:1:Threads"]);
        Assert.Equal("false", config["Import:Enabled"]);
        Assert.Equal("Debug", config["Log:Level"]);
    }

    [Fact]
    public void PreservesHostValuesAndExplicitNullAndAllowsLaterOverrides()
    {
        _files.Write("Configuration/defaults/probe.yml", """
            Probe: { FromHost: file, FromCode: file, ExplicitNull: file, Later: file }
            """);
        var builder = CreateBuilder();
        var config = builder.Configuration;
        config.AddInMemoryCollection(new Dictionary<string, string?> { ["Probe:ExplicitNull"] = null });
        config.AddCommandLine(["--Probe:FromHost=cli"]);
        config["Probe:FromCode"] = "code";

        builder.AddZStackDirectoryDefaultsWithYaml();
        config.AddInMemoryCollection(new Dictionary<string, string?> { ["Probe:Later"] = "later" });

        Assert.Equal("cli", config["Probe:FromHost"]);
        Assert.Equal("code", config["Probe:FromCode"]);
        Assert.Null(config["Probe:ExplicitNull"]);
        Assert.Equal("later", config["Probe:Later"]);
    }

    [Fact]
    public void KeepsScalarTextAndRepresentsNullAndEmptyCollectionsLikeJson()
    {
        _files.Write("Configuration/defaults/data.json", """
            {"List":["keep"],"EmptyObject":{"Key":"keep"},"Unset":"old","JsonList":[],"JsonObject":{}}
            """);
        _files.Write("Configuration/environments/Test/override.yaml", """
            List: []
            EmptyObject: {}
            Unset:
            Nulls: [null, Null, NULL, ~]
            Strings: ["null", '~', '', 0007, 2026-12-24, True, 1.20, "https://a:b"]
            Script: |-
              first
              second
            """);
        var builder = CreateBuilder();
        builder.AddZStackDirectoryDefaultsWithYaml();
        var config = builder.Configuration;
        var provider = ((IConfigurationRoot)config).Providers.Last();

        foreach (var path in new[] { "Unset", "Nulls:0", "Nulls:1", "Nulls:2", "Nulls:3", "EmptyObject", "JsonObject" })
        {
            Assert.True(provider.TryGet(path, out var value), path);
            Assert.Null(value);
        }
        Assert.Equal(string.Empty, config["JsonList"]);
        Assert.Equal(config["JsonList"], config["List"]);
        Assert.Equal("keep", config["List:0"]);
        Assert.Equal("keep", config["EmptyObject:Key"]);
        Assert.Equal(["null", "~", "", "0007", "2026-12-24", "True", "1.20", "https://a:b"],
            config.GetSection("Strings").Get<string[]>() ?? []);
        Assert.Equal("first\nsecond", config["Script"]);
    }

    [Fact]
    public void RegistrationIsIdempotentAndIsolatedAndCannotSwitchFormats()
    {
        _files.Write("settings/defaults/data.yml", "Key: first");
        var a = CreateBuilder();
        var b = CreateBuilder();
        var before = a.Configuration.Sources.Count;
        a.AddZStackDirectoryDefaultsWithYaml("settings");
        _files.Write("settings/defaults/data.yml", "Key: second");
        a.AddZStackDirectoryDefaultsWithYaml("./settings/");
        b.AddZStackDirectoryDefaultsWithYaml("settings");

        Assert.Equal(before + 1, a.Configuration.Sources.Count);
        Assert.Equal("first", a.Configuration["Key"]);
        Assert.Equal("second", b.Configuration["Key"]);
        Assert.Throws<InvalidOperationException>(() => a.AddZStackDirectoryDefaults("settings"));
        Assert.Throws<InvalidOperationException>(() => a.AddZStackDirectoryDefaultsWithYaml("other"));
        a.Environment.EnvironmentName = "Other";
        Assert.Throws<InvalidOperationException>(() => a.AddZStackDirectoryDefaultsWithYaml("settings"));

        _files.Write("other/defaults/data.json", "{}");
        var c = CreateBuilder();
        c.AddZStackDirectoryDefaults("other");
        Assert.Throws<InvalidOperationException>(() => c.AddZStackDirectoryDefaultsWithYaml("other"));
    }

    [Theory]
    [InlineData("defaults", "b.ini", "[Group]\nKey=raw-secret")]
    [InlineData("defaults", "b.yml", "GROUP: {key: null}")]
    [InlineData("environments/Test", "b.json", """{"GROUP":{"key":"raw-secret"}}""")]
    public void DuplicateCompleteKeysFailAtomicallyAcrossFormats(string layer, string other, string data)
    {
        _files.Write("Configuration/defaults/0.ini", "Initial=value");
        _files.Write($"Configuration/{layer}/a.yaml", "Group:\n  Key: raw-secret");
        _files.Write($"Configuration/{layer}/{other}", data);
        var builder = CreateBuilder();
        var count = builder.Configuration.Sources.Count;

        var error = Assert.Throws<InvalidDataException>(() => builder.AddZStackDirectoryDefaultsWithYaml());
        Assert.Contains("a.yaml", error.Message);
        Assert.Contains(other, error.Message);
        Assert.Contains("Group:Key", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("raw-secret", error.ToString());
        Assert.Equal(count, builder.Configuration.Sources.Count);
        Assert.Null(builder.Configuration["Initial"]);

        _files.Write($"Configuration/{layer}/a.yaml", "Fixed: yes");
        builder.AddZStackDirectoryDefaultsWithYaml();
        Assert.Equal("yes", builder.Configuration["Fixed"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("raw-secret")]
    [InlineData("[raw-secret]")]
    [InlineData("Key: [raw-secret")]
    [InlineData("Key: raw-secret\n---\nOther: value")]
    [InlineData("Key: &id raw-secret")]
    [InlineData("&id {Key: raw-secret}")]
    [InlineData("Key: *raw-secret")]
    [InlineData("Key: !!str raw-secret")]
    [InlineData("Key: !custom [raw-secret]")]
    [InlineData("!custom {Key: raw-secret}")]
    [InlineData("!tag Key: raw-secret")]
    [InlineData("<<: {Key: raw-secret}")]
    [InlineData("? [a, b]\n: raw-secret")]
    [InlineData("'': raw-secret")]
    [InlineData("'a:b': raw-secret")]
    [InlineData("\"a\\nb\": raw-secret")]
    [InlineData("Key: raw-secret\nkeY: 2")]
    [InlineData("Group: {A: raw-secret}\ngroup: {B: 2}")]
    [InlineData("List: [{Key: raw-secret, KEY: 2}]")]
    public void RejectsMalformedOrUnsupportedYamlWithoutExposingContent(string data)
    {
        _files.Write("Configuration/defaults/bad.yaml", data);
        var builder = CreateBuilder();
        var error = Assert.Throws<InvalidDataException>(() => builder.AddZStackDirectoryDefaultsWithYaml());
        Assert.Contains("bad.yaml", error.Message);
        Assert.DoesNotContain("raw-secret", error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void LimitsCollectionDepthIncludingTheRoot()
    {
        const string path = "Configuration/defaults/data.yaml";
        _files.Write(path, "List: " + new string('[', 64) + "raw-secret" + new string(']', 64));
        var builder = CreateBuilder();
        var error = Assert.Throws<InvalidDataException>(() => builder.AddZStackDirectoryDefaultsWithYaml());
        Assert.Contains("64", error.Message);
        Assert.DoesNotContain("raw-secret", error.ToString());

        _files.Write(path, "List: " + new string('[', 63) + "ok" + new string(']', 63));
        builder.AddZStackDirectoryDefaultsWithYaml();
        Assert.Equal("ok", builder.Configuration["List" + string.Concat(Enumerable.Repeat(":0", 63))]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsMalformedUtf8WithoutEchoingBytes(bool includeBom)
    {
        const string path = "Configuration/defaults/input.yml";
        _files.Write(path, "Key: raw-secret");
        byte[] preamble = includeBom ? [0xef, 0xbb, 0xbf] : [];
        var file = Path.Combine(_files.Path, path);
        File.WriteAllBytes(file, [.. preamble, .. File.ReadAllBytes(file), 0xc3, 0x28]);
        var builder = CreateBuilder();

        var error = Assert.Throws<InvalidDataException>(() => builder.AddZStackDirectoryDefaultsWithYaml());
        Assert.Contains("input.yml", error.Message);
        Assert.DoesNotContain("raw-secret", error.ToString());
        Assert.Null(error.InnerException);

        File.WriteAllBytes(file, [.. preamble, .. "Key: 示例"u8]);
        builder.AddZStackDirectoryDefaultsWithYaml();
        Assert.Equal("示例", builder.Configuration["Key"]);
    }

    [Fact]
    public void EnforcesBaseDirectoryEnvironmentAndExtensionRules()
    {
        var builder = CreateBuilder();
        Assert.Throws<DirectoryNotFoundException>(() => builder.AddZStackDirectoryDefaultsWithYaml());
        _files.Write("Configuration/defaults/data.toml", "Key=raw-secret");
        var error = Assert.Throws<NotSupportedException>(() => builder.AddZStackDirectoryDefaultsWithYaml());
        Assert.Contains("data.toml", error.Message);
        Assert.DoesNotContain("raw-secret", error.ToString());
        builder.Environment.EnvironmentName = "../Other";
        Assert.Throws<ArgumentException>(() => builder.AddZStackDirectoryDefaultsWithYaml());
    }

    public void Dispose() => _files.Dispose();
}
