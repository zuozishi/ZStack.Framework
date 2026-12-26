using Hangfire.Common;
using Hangfire.Console;
using Hangfire.Server;
using Hangfire.States;
using Microsoft.Extensions.Options;

namespace ZStack.Hangfire.Console;

internal sealed class ConsoleFilters : IJobFilterProvider
{
    private readonly JobFilterCollection _filters;

    public ConsoleFilters(IOptions<ConsoleOptions> options)
    {
        // 2.0.0 的两个过滤器只有内部类型和公开构造函数。按宿主构造，避免 Worker 修改全局过滤器或路由。
        _filters = new JobFilterCollection
        {
            Create<IServerFilter>("Hangfire.Console.Server.ConsoleServerFilter", options.Value),
            { Create<IApplyStateFilter>("Hangfire.Console.States.ConsoleApplyStateFilter", options.Value), int.MaxValue }
        };
    }

    public IEnumerable<JobFilter> GetFilters(Job job) => ((IJobFilterProvider)_filters).GetFilters(job);

    private static T Create<T>(string typeName, ConsoleOptions options)
    {
        var type = typeof(ConsoleOptions).Assembly.GetType(typeName);
        if (type?.GetConstructor([typeof(ConsoleOptions)])?.Invoke([options]) is T filter)
        {
            return filter;
        }
        throw new InvalidOperationException($"当前 Hangfire.Console 版本不支持宿主隔离的 {typeof(T).Name}。");
    }
}
