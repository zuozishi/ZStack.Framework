using System.Diagnostics;
using System.Text;

namespace ZStack.TemplateTests;

internal sealed class DotnetCli(string root)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async Task<string> RunAsync(string directory, params string[] arguments) =>
        await RunAsync(directory, 0, arguments);

    public Task<string> RunAsync(string directory, int expectedExitCode, params string[] arguments) =>
        ExecuteAsync(directory, expectedExitCode, null, arguments);

    public Task<string> RunWithEnvironmentAsync(
        string directory, IReadOnlyDictionary<string, string> environment, params string[] arguments) =>
        ExecuteAsync(directory, 0, environment, arguments);

    private async Task<string> ExecuteAsync(string directory, int expectedExitCode,
        IReadOnlyDictionary<string, string>? environment, string[] arguments)
    {
        using var process = Start(directory, arguments, environment);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var output = await stdout + await stderr;
            Assert.True(process.ExitCode == expectedExitCode,
                $"dotnet {string.Join(' ', arguments)} 返回 {process.ExitCode}，预期 {expectedExitCode}。\n{output}");
            return output;
        }
        finally
        {
            await StopAsync(process);
        }
    }

    public Task WithServerAsync(string assembly, Func<HttpClient, Task> check, params string[] options) =>
        WithServerEnvironmentAsync(assembly, null, check, options);

    public Task WithServerEnvironmentAsync(string assembly, IReadOnlyDictionary<string, string>? environment,
        Func<HttpClient, Task> check, params string[] options) =>
        WithServerEnvironmentAsync(assembly, environment, (client, output) =>
        {
            // 持续读取后台服务的输出，避免进程因管道写满而阻塞。
            _ = output.BaseStream.CopyToAsync(Stream.Null, Token);
            return check(client);
        }, options);

    public async Task WithServerEnvironmentAsync(string assembly, IReadOnlyDictionary<string, string>? environment,
        Func<HttpClient, StreamReader, Task> check, params string[] options)
    {
        using var process = Start(root, [assembly, "--urls", "http://127.0.0.1:0",
            "--Logging:LogLevel:Default=Warning", "--Logging:LogLevel:Microsoft.Hosting.Lifetime=Information", .. options], environment);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            var startup = new StringBuilder();
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                startup.AppendLine(line);
                const string prefix = "http://127.0.0.1:";
                var index = line.IndexOf(prefix, StringComparison.Ordinal);
                if (index < 0)
                {
                    continue;
                }

                // Serilog 可能为地址加引号。仅读取回环地址后的十进制端口。
                var end = index + prefix.Length;
                while (end < line.Length && char.IsAsciiDigit(line[end]))
                {
                    end++;
                }
                if (end == index + prefix.Length)
                {
                    continue;
                }
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
                {
                    BaseAddress = new Uri(line[index..end]),
                    Timeout = TimeSpan.FromSeconds(10)
                };
                await check(client, process.StandardOutput);
                return;
            }

            Assert.Fail($"应用未监听本机端口。\n{startup}\n{await errors}");
        }
        finally
        {
            await StopAsync(process);
        }
    }

    private Process Start(string directory, string[] arguments, IReadOnlyDictionary<string, string>? environment)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // 源码打包使用仓库原有依赖缓存。模板安装和生成完全在本次测试目录中进行。
        if (arguments[0] != "pack")
        {
            start.Environment["DOTNET_CLI_HOME"] = Path.Combine(root, "cli");
            start.Environment["DOTNET_NEW_HOME"] = Path.Combine(root, "templates");
        }
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        // 隔离开发机的配置和实库凭据。只有指定的应用进程才接收本次测试的回环配置。
        string[] isolated = ["Ids__", "QingTuiCache__", "OTEL_", "OpenTelemetry__", "OpenApi__", "Serilog__", "Cache__", "Hangfire__",
            "QingTuiClient__", "Import__", "Orders__", "ConnectionStrings__", "DbConnection__", "EventBus__",
            "EventBusDemo__", "ZSTACK_TEST_RABBITMQ_", "SQLCONNSTR_", "SQLAZURECONNSTR_", "CUSTOMCONNSTR_",
            "MYSQLCONNSTR_", "POSTGRESQLCONNSTR_", "ORACLECONNSTR_"];
        foreach (var key in start.Environment.Keys.ToArray())
        {
            var name = key.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) ? key["DOTNET_".Length..]
                : key.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase) ? key["ASPNETCORE_".Length..] : key;
            name = name.Replace(":", "__", StringComparison.Ordinal);
            if (isolated.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                start.Environment.Remove(key);
            }
        }
        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                start.Environment[key] = value;
            }
        }
        return Process.Start(start) ?? throw new InvalidOperationException("无法启动 dotnet。");
    }

    private static async Task StopAsync(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
        }
    }
}
