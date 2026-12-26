using System.Diagnostics;
using Hangfire.Client;
using Hangfire.Server;

namespace ZStack.Hangfire;

internal sealed class JobTracingFilter : IClientFilter, IServerFilter
{
    private const string ParentKey = "ZStack.TraceParent";
    private const string ActivityKey = "ZStack.Hangfire.Activity";
    private static readonly ActivitySource Source = new("ZStack.Hangfire");

    public void OnCreating(CreatingContext context)
    {
        if (Source.HasListeners() && Activity.Current is { IdFormat: ActivityIdFormat.W3C } current)
        {
            context.SetJobParameter(ParentKey, current.Id);
        }
    }

    public void OnCreated(CreatedContext context) { }

    public void OnPerforming(PerformingContext context)
    {
        if (!Source.HasListeners())
        {
            return;
        }

        // 每次尝试单独开始追踪。没有来源的定时任务也可作为根跨度。
        var value = context.GetJobParameter<string>(ParentKey, allowStale: true);
        ActivityContext.TryParse(value, null, isRemote: true, out var parent);
        var activity = Source.StartActivity("Hangfire.Execute", ActivityKind.Consumer, parent);
        if (activity is not null)
        {
            activity.SetTag("zstack.job.type", context.BackgroundJob.Job.Type.Name);
            context.Items[ActivityKey] = activity;
        }
    }

    public void OnPerformed(PerformedContext context)
    {
        if (context.Items.TryGetValue(ActivityKey, out var item) && item is Activity activity)
        {
            activity.SetStatus(context.Exception is null && !context.Canceled
                ? ActivityStatusCode.Ok : ActivityStatusCode.Error);
            activity.Dispose();
        }
    }
}
