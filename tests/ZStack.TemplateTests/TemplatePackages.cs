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
        // 阻止生成项目继承临时目录上层的版本和构建约定。
        foreach (var file in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
            _workspace.Write(file, "<Project />");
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

    public async Task<string> GenerateAsync(string template, string name, bool directoryConfig = false,
        params string[] switches)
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

        arguments.AddRange(switches);
        var output = Path.Combine(Workspace, name);
        Assert.False(Directory.Exists(output));
        await Dotnet.RunAsync(Workspace, [.. arguments]);
        Assert.True(File.Exists(Path.Combine(output, ".gitignore")));
        var hangfire = switches.Any(option => option.StartsWith("--hangfire", StringComparison.Ordinal));
        var serilog = switches.Contains("--serilog") || switches.Contains("--hangfire-serilog");
        Assert.Equal(serilog, File.Exists(Path.Combine(output, "SERILOG.md")));
        var scalar = switches.Contains("--scalar");
        var exceptions = switches.Contains("--exceptions");
        var unify = switches.Contains("--unify-result");
        Assert.Equal(exceptions || unify, File.Exists(Path.Combine(output, "RESULTS.md")));
        var openApi = scalar || switches.Contains("--openapi");
        Assert.Equal(openApi, File.Exists(Path.Combine(output, "OPENAPI.md")));
        var qingTui = switches.Contains("--qingtui");
        var cache = HasOption("--cache") || HasOption("--query-cache");
        var sqlSugar = HasOption("--query-cache") || HasOption("--sqlsugar") || HasOption("--sqlsugar-provider");
        var eventBus = HasOption("--eventbus");
        Assert.Equal(sqlSugar, File.Exists(Path.Combine(output, "SQLSUGAR.md")));
        Assert.Equal(eventBus, File.Exists(Path.Combine(output, "EVENTBUS.md")));
        Assert.Equal(cache, File.Exists(Path.Combine(output, "CACHE.md")));
        Assert.Equal(hangfire, File.Exists(Path.Combine(output, "HANGFIRE.md")));
        Assert.Equal(qingTui, File.Exists(Path.Combine(output, "QINGTUI.md")));
        var source = template == "zstack-console" ? output : Path.Combine(output, "src");
        Assert.Equal(sqlSugar, File.Exists(Path.Combine(source, "OrderDatabase.cs")));
        Assert.Equal(eventBus, File.Exists(Path.Combine(source, "OrderMessaging.cs")));
        var program = await File.ReadAllTextAsync(Path.Combine(source, "Program.cs"), TestContext.Current.CancellationToken);
        foreach (var path in Directory.EnumerateFiles(output, "*.cs", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain(File.ReadLines(path), line => line.TrimStart().StartsWith("#if", StringComparison.Ordinal)
                || line.TrimStart().StartsWith("#endif", StringComparison.Ordinal));
        }
        Assert.Equal(serilog ? 1 : 0, program.Split("AddZStackSerilog(").Length - 1);
        Assert.Equal(exceptions, program.Contains("AddZStackExceptions(", StringComparison.Ordinal));
        Assert.Equal(unify, program.Contains("AddZStackUnifyResult(", StringComparison.Ordinal));
        Assert.Equal(openApi, program.Contains("AddZStackOpenApi(", StringComparison.Ordinal));
        Assert.Equal(openApi, program.Contains("MapZStackOpenApi(", StringComparison.Ordinal));
        Assert.Equal(scalar, program.Contains("MapZStackScalar(", StringComparison.Ordinal));
        Assert.Equal(cache, program.Contains("IZStackCache", StringComparison.Ordinal));
        Assert.Equal(sqlSugar, program.Contains("AddOrderDatabase(", StringComparison.Ordinal));
        Assert.Equal(eventBus, program.Contains("AddOrderMessaging(", StringComparison.Ordinal));
        Assert.Equal(qingTui, program.Contains("AddZStackQingTui", StringComparison.Ordinal));
        var project = await File.ReadAllTextAsync(Path.Combine(source, name + ".csproj"), TestContext.Current.CancellationToken);
        Assert.Equal(qingTui, project.Contains($"Include=\"ZStack.QingTui\" Version=\"[{Version}]\"", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(output, ".template.config")));
        await Dotnet.RunAsync(output, "restore", "--source", _feed, "--packages", Cache,
            $"-p:RestoreFallbackFolders={_fallback}");
        return output;

        bool HasOption(string option)
        {
            var index = Array.IndexOf(switches, option);
            return index >= 0 && switches.ElementAtOrDefault(index + 1) is not ("none" or "false");
        }
    }

    public void CheckJobReferences(string directory, string storage, bool serilog, bool dashboard,
        params string[] libraries)
    {
        List<string> expected = [.. libraries, "ZStack.Hangfire", "ZStack.Hangfire.Console"];
        if (storage != "memory")
        {
            expected.Add("ZStack.Hangfire." + storage);
        }
        if (serilog)
        {
            expected.Add("ZStack.Hangfire.Serilog");
            expected.Add("ZStack.Logging.Serilog");
        }
        if (dashboard)
        {
            expected.Add("ZStack.Hangfire.AspNetCore");
        }
        CheckReferences(directory, [.. expected]);

        using var assets = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "obj", "project.assets.json")));
        var target = assets.RootElement.GetProperty("targets").GetProperty(Framework);
        var names = target.EnumerateObject().Select(p => p.Name.Split('/')[0]).ToHashSet();
        Assert.Equal(storage == "memory", names.Contains("Hangfire.InMemory"));
        Assert.Equal(storage == "Redis", names.Contains("StackExchange.Redis"));
        Assert.Equal(storage == "PostgreSql", names.Contains("Npgsql"));
        Assert.Equal(storage == "SqlServer", names.Contains("Microsoft.Data.SqlClient"));
        Assert.Equal(serilog, names.Contains("ZStack.Hangfire.Serilog"));
        Assert.Equal(dashboard, names.Contains("Hangfire.AspNetCore"));
    }

    public void CheckReferences(string directory, params string[] libraries)
    {
        var path = Path.Combine(directory, "obj", "project.assets.json");
        using var assets = JsonDocument.Parse(File.ReadAllBytes(path));
        var target = assets.RootElement.GetProperty("targets").GetProperty(Framework);
        var packages = target.EnumerateObject().Where(p =>
            !p.Name.StartsWith("Microsoft.", StringComparison.Ordinal) &&
            !p.Name.StartsWith("System.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(libraries.Contains("ZStack.AspNetCore.OpenApi"),
            target.EnumerateObject().Any(p => p.Name.StartsWith("Microsoft.AspNetCore.OpenApi/", StringComparison.Ordinal)));
        Assert.Equal(libraries.Contains("ZStack.AspNetCore.Scalar"),
            packages.Any(p => p.Name.StartsWith("Scalar.AspNetCore/", StringComparison.Ordinal)));
        packages = packages.Where(p => !p.Name.StartsWith("Scalar.AspNetCore/", StringComparison.Ordinal)).ToArray();
        var logging = libraries.Contains("ZStack.Logging.Serilog");
        foreach (var package in new[] { "Serilog", "Serilog.Extensions.Hosting", "Serilog.Sinks.File", "Serilog.Sinks.Console" })
        {
            Assert.Equal(logging, packages.Any(p => p.Name.StartsWith(package + "/", StringComparison.Ordinal)));
        }
        if (logging)
        {
            packages = packages.Where(p => !p.Name.StartsWith("Serilog/", StringComparison.Ordinal) &&
                !p.Name.StartsWith("Serilog.", StringComparison.Ordinal)).ToArray();
        }
        var telemetry = libraries.Contains("ZStack.OpenTelemetry");
        Assert.Equal(telemetry, packages.Any(p => p.Name.StartsWith("OpenTelemetry/", StringComparison.Ordinal)));
        Assert.Equal(libraries.Contains("ZStack.OpenTelemetry.AspNetCore"),
            packages.Any(p => p.Name.StartsWith("OpenTelemetry.Instrumentation.AspNetCore/", StringComparison.Ordinal)));
        if (telemetry)
        {
            packages = packages.Where(p => !p.Name.StartsWith("OpenTelemetry", StringComparison.Ordinal)).ToArray();
        }
        if (libraries.Contains("ZStack.Caching.Redis"))
        {
            Assert.Contains(packages, p => p.Name.StartsWith("StackExchange.Redis/", StringComparison.Ordinal));
            packages = packages.Where(p => !p.Name.StartsWith("StackExchange.Redis/", StringComparison.Ordinal) &&
                !p.Name.StartsWith("Pipelines.Sockets.Unofficial/", StringComparison.Ordinal)).ToArray();
        }
        var bus = libraries.Contains("ZStack.Messaging.EasyNetQ");
        var sqlSugar = libraries.Contains("ZStack.SqlSugar");
        Assert.Equal(bus, packages.Any(p => p.Name.StartsWith("EasyNetQ/", StringComparison.Ordinal)));
        Assert.Equal(bus, packages.Any(p => p.Name.StartsWith("RabbitMQ.Client/", StringComparison.Ordinal)));
        Assert.Equal(sqlSugar, packages.Any(p => p.Name.StartsWith("SqlSugarCoreNoDrive/", StringComparison.Ordinal)));
        if (libraries.Contains("ZStack.Hangfire") || sqlSugar || bus)
        {
            packages = packages.Where(p => p.Name.StartsWith("ZStack.", StringComparison.Ordinal)).ToArray();
        }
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
