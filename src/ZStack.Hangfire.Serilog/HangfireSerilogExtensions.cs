using System.Globalization;
using Hangfire.Common;
using Hangfire.Console;
using Hangfire.Server;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Configuration;
using Serilog.Core;
using Serilog.Events;
using ZStack.Hangfire.Console;

namespace ZStack.Hangfire.Serilog;

/// <summary>把宿主 Serilog 管道中的事件转发到当前 Hangfire 任务的控制台。</summary>
public static class HangfireSerilogExtensions
{
    /// <summary>先选择任务存储，再启用控制台和日志上下文。不会替换应用的日志提供程序。</summary>
    public static IServiceCollection AddZStackHangfireSerilog(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddZStackHangfireConsole();
        if (!services.Any(d => !d.IsKeyedService && d.ServiceType == typeof(JobLogSink)))
        {
            services.AddSingleton<JobLogSink>();
            services.AddKeyedSingleton<IJobFilterProvider>(typeof(HangfireOptions),
                (sp, _) => sp.GetRequiredService<JobLogSink>());
        }
        return services;
    }

    /// <summary>接入该宿主的 Serilog 管道。仅同步转发任务中的消息正文和级别，默认从 Information 开始。</summary>
    public static LoggerConfiguration ZStackHangfire(this LoggerSinkConfiguration writeTo, IServiceProvider services,
        LogEventLevel restrictedToMinimumLevel = LogEventLevel.Information)
    {
        ArgumentNullException.ThrowIfNull(writeTo);
        ArgumentNullException.ThrowIfNull(services);
        return writeTo.Sink(services.GetRequiredService<JobLogSink>(), restrictedToMinimumLevel);
    }
}

internal sealed class JobLogSink : ILogEventSink, IJobFilterProvider, IServerFilter
{
    private readonly AsyncLocal<Session?> _current = new();
    private readonly JobFilterCollection _filters;

    public JobLogSink()
    {
        _filters = new JobFilterCollection { { this, int.MaxValue } };
    }

    public IEnumerable<JobFilter> GetFilters(Job job) => ((IJobFilterProvider)_filters).GetFilters(job);

    public void OnPerforming(PerformingContext context) => _current.Value = new Session(context);

    public void OnPerformed(PerformedContext context)
    {
        // 已捕获执行上下文的子任务也会看到会话失效，避免在作业结束后继续写入。
        _current.Value?.Close();
        _current.Value = null;
    }

    public void Emit(LogEvent logEvent) => _current.Value?.Write(logEvent);

    private sealed class Session(PerformContext context)
    {
        private readonly Lock _gate = new();
        private PerformContext? _context = context;
        private bool _writing;

        public void Write(LogEvent logEvent)
        {
            lock (_gate)
            {
                if (_context is null || _writing)
                {
                    return;
                }
                _writing = true;
                try
                {
                    _context.WriteLine("[{0}] {1}", logEvent.Level, logEvent.RenderMessage(CultureInfo.InvariantCulture));
                }
                finally
                {
                    _writing = false;
                }
            }
        }

        public void Close()
        {
            lock (_gate)
            {
                _context = null;
            }
        }
    }
}
