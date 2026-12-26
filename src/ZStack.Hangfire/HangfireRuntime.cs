using Hangfire;
using Hangfire.Common;
using Hangfire.Server;
using Hangfire.States;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ZStack.Hangfire;

internal sealed class ServerRegistration;

internal sealed class JobExecution
{
    public PerformContext? Context { get; set; }
}

internal sealed class HangfireRuntime
{
    public JobStorage Storage { get; }
    public IJobFilterProvider Filters { get; }

    public HangfireRuntime([FromKeyedServices(typeof(HangfireOptions))] IEnumerable<IJobFilterProvider> providers,
        IEnumerable<JobStorage> storages, IOptions<HangfireOptions> options)
    {
        var instances = storages.ToArray();
        Storage = instances.Length == 1 ? instances[0] :
            throw new InvalidOperationException("Hangfire 需要唯一的 JobStorage。");

        // 客户端、调度器与执行器使用同一组本地过滤器，不修改 GlobalJobFilters。
        var retry = new AutomaticRetryAttribute { Attempts = options.Value.RetryAttempts };
        if (options.Value.RetryDelaysInSeconds is { Length: > 0 } delays)
        {
            retry.DelaysInSeconds = delays;
        }
        var defaults = new JobFilterCollection
        {
            new CaptureCultureAttribute(),
            retry,
            new StatisticsHistoryAttribute(),
            new ContinuationsSupportAttribute(),
            new JobTracingFilter()
        };
        Filters = new JobFilterProviderCollection(
            [defaults, .. providers, new JobFilterAttributeFilterProvider(cacheAttributeInstances: false)]);
    }
}

internal sealed class HangfireHostedService(
    HangfireRuntime runtime,
    IRecurringJobManager recurring,
    IEnumerable<RecurringDefinition> definitions,
    IServiceScopeFactory scopes,
    IOptions<HangfireOptions> options,
    ServerRegistration? registration = null) : IHostedService, IDisposable
{
    private BackgroundJobServer? _server;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // 同一宿主先写入定义，再开始消费，与扩展方法的调用先后无关。
        foreach (var definition in definitions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            definition.Register(recurring);
        }

        if (registration is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var settings = options.Value.Server;
            _server = new BackgroundJobServer(new BackgroundJobServerOptions
            {
                ServerName = settings.ServerName,
                WorkerCount = settings.WorkerCount,
                HeartbeatInterval = settings.HeartbeatInterval,
                ServerCheckInterval = settings.ServerCheckInterval,
                ServerTimeout = settings.ServerTimeout,
                StopTimeout = settings.StopTimeout,
                Queues = settings.Queues ?? [EnqueuedState.DefaultQueue],
                SchedulePollingInterval = settings.SchedulePollingInterval,
                CancellationCheckInterval = settings.CancellationCheckInterval,
                ShutdownTimeout = settings.ShutdownTimeout,
                Activator = new ScopedActivator(scopes),
                FilterProvider = runtime.Filters
            }, runtime.Storage);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_server is { } server)
        {
            server.SendStop();
            await server.WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose() => _server?.Dispose();

    private sealed class ScopedActivator(IServiceScopeFactory factory) : JobActivator
    {
        public override JobActivatorScope BeginScope(PerformContext context)
        {
            var scope = factory.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<JobExecution>().Context = context;
            return new Scope(scope);
        }

        private sealed class Scope(AsyncServiceScope scope) : JobActivatorScope
        {
            public override object Resolve(Type type) => scope.ServiceProvider.GetRequiredService(type);

            // Hangfire 的作用域释放入口是同步的，也要等待只实现 IAsyncDisposable 的依赖。
            public override void DisposeScope() => scope.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
