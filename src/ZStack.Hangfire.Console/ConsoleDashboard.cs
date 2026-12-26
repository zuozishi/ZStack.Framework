using Hangfire;
using Hangfire.Console;
using Hangfire.Dashboard;

namespace ZStack.Hangfire.Console;

internal static class ConsoleDashboard
{
    private static readonly Lock Gate = new();
    private static Appearance? _installed;

    public static void Install(ConsoleOptions options)
    {
        // 上游用进程级 DashboardRoutes 和 JobHistoryRenderer 安装资源，只能安装一次。
        var appearance = new Appearance(options.PollInterval, options.BackgroundColor, options.TextColor, options.TimestampColor);
        lock (Gate)
        {
            if (_installed is not null)
            {
                if (_installed != appearance)
                {
                    throw new InvalidOperationException("同一进程的 Hangfire.Console 管理页须使用相同轮询间隔和颜色。");
                }
                return;
            }
            if (DashboardRoutes.Routes.FindDispatcher("/console/progress") is not null)
            {
                throw new InvalidOperationException("已注册原生 Hangfire.Console 管理界面，不能重复调用 UseConsole。");
            }

            GlobalConfiguration.Configuration.UseConsole(new ConsoleOptions
            {
                PollInterval = appearance.Interval,
                BackgroundColor = appearance.Background,
                TextColor = appearance.Text,
                TimestampColor = appearance.Timestamp
            });
            DashboardRoutes.AddJavaScript(typeof(ConsoleDashboard).Assembly, "ZStack.Hangfire.Console.ReadOnlyProgress.js");
            _installed = appearance;
        }
    }

    private sealed record Appearance(int Interval, string Background, string Text, string Timestamp);
}
