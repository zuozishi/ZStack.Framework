using System.Diagnostics;
using System.Text.Json;

namespace ZStack.Database.Deploy.Tests;

public sealed class ConcurrencyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentProcessesCommitEveryVersionOnce(bool create)
    {
        using var db = new DeploymentFixture();
        db.Configure("CREATE TABLE counter (n INTEGER); INSERT INTO counter VALUES(0);",
            "UPDATE counter SET n = n + 1;");
        if (!create)
        {
            db.Run("apply", "--create", "--to", "1");
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(40));
        var reports = await Task.WhenAll(DeployAsync(db, stop.Token), DeployAsync(db, stop.Token));
        Assert.Single(reports, r => r.GetProperty("steps")[1].GetProperty("state").GetString() == "executed");
        Assert.Equal(create ? 1 : 0, reports.Count(r => r.GetProperty("created").GetBoolean()));
        Assert.Equal(1L, db.Scalar("SELECT n FROM counter"));
        Assert.Equal(2L, db.Scalar("SELECT COUNT(*) FROM __zstack_migrations"));
    }

    private static async Task<JsonElement> DeployAsync(DeploymentFixture db, CancellationToken token)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = db.Root,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            ArgumentList =
            {
                typeof(Cli).Assembly.Location, "apply", "--config", db.Config, "--json", "--create", "--timeout", "15"
            }
        };
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(token);
            var error = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            Assert.True(process.ExitCode == 0, await error);
            return JsonSerializer.Deserialize<JsonElement>(await output);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
