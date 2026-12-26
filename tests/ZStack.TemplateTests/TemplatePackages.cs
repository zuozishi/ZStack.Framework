using System.IO.Compression;
using System.Reflection;
using System.Text.Json;

namespace ZStack.TemplateTests;

public sealed class TemplatePackages : IAsyncLifetime
{
    private readonly TestDirectory _workspace = new();
    private string _feed = null!;
    private string _fallback = null!;
    private string Workspace => _workspace.Path;
    private string Cache => Path.Combine(Workspace, "cache");
    private static string Version => Metadata("ZStackVersion");
    internal static string Framework => Metadata("TargetFramework");
    internal DotnetCli Dotnet { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Dotnet = new DotnetCli(Workspace);
        if (Environment.GetEnvironmentVariable("ZSTACK_TEMPLATE_FEED") is { } feed)
        {
            // CI 使用已核验的同一批包。单独运行 dotnet test 时在临时目录重新打包。
            _feed = feed;
            _fallback = Environment.GetEnvironmentVariable("ZSTACK_TEMPLATE_FALLBACK")
                ?? throw new InvalidOperationException("缺少外部依赖缓存目录。");
        }
        else
        {
            var solution = "ZStack.Framework.slnx";
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, solution)))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            var outputs = Path.Combine(Workspace, "build");
            _feed = Path.Combine(Workspace, "packages");
            await Dotnet.RunAsync(root.FullName, "pack", solution, "-c", "Release",
                $"-p:ArtifactsPath={outputs}", "-o", _feed);
            var assets = Path.Combine(outputs, "obj", "ZStack.Configuration", "project.assets.json");
            using var restore = JsonDocument.Parse(await File.ReadAllTextAsync(assets, TestContext.Current.CancellationToken));
            _fallback = restore.RootElement.GetProperty("project").GetProperty("restore")
                .GetProperty("packagesPath").GetString()!;
        }

        var console = CheckTemplate("ConsoleApp");
        var web = CheckTemplate("WebApi");
        await Dotnet.RunAsync(Workspace, "new", "install", console, web);
    }

    public async Task<string> GenerateAsync(string template, string name, bool directoryConfig = false)
    {
        List<string> arguments = ["new", template, "-n", name, "--no-update-check"];
        if (Framework != "net10.0")
        {
            arguments.AddRange(["-f", Framework]);
        }
        if (directoryConfig)
        {
            arguments.Add("--directory-config");
        }

        var output = Path.Combine(Workspace, name);
        Assert.False(Directory.Exists(output));
        await Dotnet.RunAsync(Workspace, [.. arguments]);
        Assert.True(File.Exists(Path.Combine(output, ".gitignore")));
        Assert.False(Directory.Exists(Path.Combine(output, ".template.config")));
        await Dotnet.RunAsync(output, "restore", "--source", _feed, "--packages", Cache,
            $"-p:RestoreFallbackFolders={_fallback}");
        return output;
    }

    public void CheckReferences(string directory, params string[] libraries)
    {
        var path = Path.Combine(directory, "obj", "project.assets.json");
        using var assets = JsonDocument.Parse(File.ReadAllBytes(path));
        var target = assets.RootElement.GetProperty("targets").GetProperty(Framework);
        var packages = target.EnumerateObject().Where(p =>
            !p.Name.StartsWith("Microsoft.", StringComparison.Ordinal) &&
            !p.Name.StartsWith("System.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(libraries.Length, packages.Length);
        foreach (var library in libraries)
        {
            var dependency = target.GetProperty($"{library}/{Version}");
            Assert.Equal("package", dependency.GetProperty("type").GetString());
            var file = $"{library}.{Version}.nupkg";
            var installed = Path.Combine(Cache, library.ToLowerInvariant(), Version.ToLowerInvariant(), file.ToLowerInvariant());
            Assert.Equal(File.ReadAllBytes(Path.Combine(_feed, file)), File.ReadAllBytes(installed));
        }
    }

    private string CheckTemplate(string name)
    {
        var file = Path.Combine(_feed, $"ZStack.Framework.Templates.{name}.{Version}.nupkg");
        using var zip = ZipFile.OpenRead(file);
        Assert.NotNull(zip.GetEntry("content/.template.config/template.json"));
        Assert.NotNull(zip.GetEntry("README.md"));
        Assert.DoesNotContain(zip.Entries, entry =>
            entry.FullName.Contains("/obj/") || entry.FullName.Contains("/bin/") ||
            entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        return file;
    }

    private static string Metadata(string key) => typeof(TemplatePackages).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    public ValueTask DisposeAsync()
    {
        _workspace.Dispose();
        return ValueTask.CompletedTask;
    }
}
