using System.Diagnostics;
using System.Text;

namespace ZStack.TemplateTests;

internal sealed class DotnetCli(string root)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async Task<string> RunAsync(string directory, params string[] arguments) =>
        await RunAsync(directory, 0, arguments);

    public async Task<string> RunAsync(string directory, int expectedExitCode, params string[] arguments)
    {
        using var process = Start(directory, arguments);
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

    public async Task WithServerAsync(string assembly, Func<HttpClient, Task> check)
    {
        using var process = Start(root, assembly, "--urls", "http://127.0.0.1:0",
            "--Logging:LogLevel:Default=Warning", "--Logging:LogLevel:Microsoft.Hosting.Lifetime=Information");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            var startup = new StringBuilder();
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                startup.AppendLine(line);
                var index = line.IndexOf("http://127.0.0.1:", StringComparison.Ordinal);
                if (index < 0)
                {
                    continue;
                }

                using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
                {
                    BaseAddress = new Uri(line[index..].Trim()),
                    Timeout = TimeSpan.FromSeconds(10)
                };
                await check(client);
                return;
            }

            Assert.Fail($"应用未监听本机端口。\n{startup}\n{await errors}");
        }
        finally
        {
            await StopAsync(process);
        }
    }

    private Process Start(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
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
        start.Environment.Remove("Import__BatchSize");
        start.Environment.Remove("Orders__DefaultStatus");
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
