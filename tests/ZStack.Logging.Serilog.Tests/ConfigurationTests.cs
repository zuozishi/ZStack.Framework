using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Serilog;

namespace ZStack.Logging.Serilog.Tests;

public sealed class ConfigurationTests
{
    [Theory]
    [InlineData("", "sample-private")]
    [InlineData(":MinimumLevel", "sample-private")]
    [InlineData(":MinimumLevel:Default", "1")]
    [InlineData(":MinimumLevel:Default:Unknown", "sample-private")]
    [InlineData(":MinimumLevel:Override:Company", "sample-private")]
    [InlineData(":MinimumLevel:Unknown", "sample-private")]
    [InlineData(":MinimumLevel:Override", "sample-private")]
    [InlineData(":SensitiveProperties:0", " ")]
    [InlineData(":Using:0", "sample-private")]
    [InlineData(":Enrich:0", "sample-private")]
    [InlineData(":WriteTo:0", "sample-private")]
    [InlineData(":WriteTo:0:Name", "File")]
    [InlineData(":WriteTo:0:Name", "sample-private")]
    [InlineData(":WriteTo:0:Args:path", "sample-private")]
    [InlineData(":WriteTo", "sample-private")]
    [InlineData(":Unknown", "sample-private")]
    public void Rejects_invalid_configuration_without_echoing_values(string field, string value)
    {
        var config = new ConfigurationManager { ["Serilog" + field] = value };
        var services = new ServiceCollection();
        var error = Assert.Throws<OptionsValidationException>(() => services.AddZStackSerilog(config));
        Assert.DoesNotContain("sample-private", error.ToString());
        Assert.Empty(services);
    }

    [Fact]
    public void Rejects_a_directory_or_repeated_file_destination()
    {
        using var directory = new TestDirectory();
        var config = new ConfigurationManager
        {
            ["Serilog:WriteTo:0:Name"] = "File",
            ["Serilog:WriteTo:0:Args:path"] = directory.Path
        };
        Assert.Throws<OptionsValidationException>(() => config.CreateZStackSerilog());
        config["Serilog:WriteTo:0:Args:path"] = Path.Combine(directory.Path, "orders.log");
        config["Serilog:WriteTo:1:Name"] = "File";
        config["Serilog:WriteTo:1:Args:path"] = Path.Combine(directory.Path, ".", "orders.log");
        Assert.Throws<OptionsValidationException>(() => config.CreateZStackSerilog());
    }

    [Fact]
    public void Rejects_ambiguous_outputs_and_double_registration()
    {
        var config = new ConfigurationManager
        {
            ["Serilog:WriteTo:0:Name"] = "Console",
            ["Serilog:WriteTo:0:Args:formatter"] = "Json",
            ["Serilog:WriteTo:0:Args:outputTemplate"] = "{Message}"
        };
        Assert.Throws<OptionsValidationException>(() => config.CreateZStackSerilog());
        var duplicate = new ConfigurationManager { ["Serilog:WriteTo:0"] = "Console", ["Serilog:WriteTo:1"] = "console" };
        Assert.Throws<OptionsValidationException>(() => duplicate.CreateZStackSerilog());
        var root = new ConfigurationManager();
        var services = new ServiceCollection();
        services.AddZStackSerilog(root);
        Assert.Throws<InvalidOperationException>(() => services.AddZStackSerilog(root));
        var existing = new ServiceCollection();
        existing.AddSerilog((_, _) => { }, preserveStaticLogger: true);
        Assert.Throws<InvalidOperationException>(() => existing.AddZStackSerilog(root));
    }
}
