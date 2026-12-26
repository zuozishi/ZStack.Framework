using Hangfire;
using Hangfire.Common;
using Hangfire.Console;
using Hangfire.Console.Extensions;
using Hangfire.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ZStack.Hangfire.Console;

/// <summary>为当前宿主的 Hangfire 任务启用原生控制台进度条。</summary>
public static class HangfireConsoleExtensions
{
    /// <summary>在 AddZStackHangfire 后调用。保留原生 IProgressBarFactory 与 PerformContext API。</summary>
    public static IServiceCollection AddZStackHangfireConsole(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => !d.IsKeyedService && d.ServiceType == typeof(IBackgroundJobClientV2)) ||
            !services.Any(d => !d.IsKeyedService && d.ServiceType == typeof(PerformContext)))
        {
            throw new InvalidOperationException("请先通过 AddZStackHangfire 选择存储。");
        }
        if (services.Any(d => d.IsKeyedService && d.KeyedImplementationType == typeof(ConsoleFilters)))
        {
            return services;
        }
        if (services.Any(d => !d.IsKeyedService && (d.ServiceType == typeof(IProgressBarFactory) ||
            d.ServiceType == typeof(IPerformingContextAccessor))))
        {
            throw new InvalidOperationException("已存在 Hangfire.Console 注册，请只使用一个进度条注册入口。");
        }

        services.AddOptions<ConsoleOptions>()
            .Configure<IOptions<HangfireOptions>>((options, hangfire) => Bind(options, hangfire.Value.Console))
            .Validate(o => o.ExpireIn >= TimeSpan.FromMinutes(1), "Hangfire:Console:ExpireIn 至少为一分钟。")
            .Validate(o => o.PollInterval >= 100, "Hangfire:Console:PollInterval 至少为 100 毫秒。")
            .Validate(o => IsColor(o.BackgroundColor) && IsColor(o.TextColor) && IsColor(o.TimestampColor),
                "Hangfire:Console 颜色必须使用 #RRGGBB 格式。")
            .ValidateOnStart();
        services.TryAddSingleton<IOptions<ConsoleOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptionsMonitor<ConsoleOptions>>().CurrentValue));

        services.AddKeyedSingleton<IJobFilterProvider, ConsoleFilters>(typeof(HangfireOptions));
        services.AddScoped<IPerformingContextAccessor, JobContextAccessor>();
        services.AddScoped<IProgressBarFactory, ProgressBarFactory>();
        services.AddOptions<DashboardOptions>(nameof(HangfireOptions)).Configure<IOptions<ConsoleOptions>>(
            (_, options) => ConsoleDashboard.Install(options.Value));
        return services;
    }

    private static bool IsColor(string? color) =>
        color is { Length: 7 } && color[0] == '#' && color.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    private static void Bind(ConsoleOptions options, IConfigurationSection? section)
    {
        if (section is null)
        {
            return;
        }

        try
        {
            section.Bind(options, settings => settings.ErrorOnUnknownConfiguration = true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException)
        {
            throw new OptionsValidationException(Options.DefaultName, typeof(ConsoleOptions),
                ["Hangfire:Console 包含未知字段或无效值，请检查配置。"]);
        }
    }

    // PerformingContext 与原始 PerformContext 共享 Items。作用域来自作业激活器，每次尝试独立。
    private sealed class JobContextAccessor(PerformContext context) : IPerformingContextAccessor
    {
        private readonly PerformingContext _current = new(context);
        public PerformingContext Get() => _current;
    }
}
