using System.Diagnostics;

namespace ZStack.QingTui;

internal static class QingTuiTracing
{
    internal static readonly ActivitySource Source = new("ZStack.QingTui");

    // 操作名、消息种类和收件范围只来自库内固定值，不能使用地址、配置或请求数据。
    internal static Activity? StartRequest(string operation, HttpMethod method, string? messageType = null,
        string? recipient = null)
    {
        var activity = Source.StartActivity("QingTui.Request", ActivityKind.Client);
        if (activity?.IsAllDataRequested == true)
        {
            activity.SetTag("zstack.qingtui.operation", operation);
            activity.SetTag("http.request.method", method.Method);
            if (messageType is not null)
                activity.SetTag("zstack.qingtui.message.type", messageType);
            if (recipient is not null)
                activity.SetTag("zstack.qingtui.recipient", recipient);
        }
        return activity;
    }

    internal static void Complete<T>(Activity? activity, T result)
    {
        if (activity?.IsAllDataRequested != true)
            return;
        // 待办批量接口允许业务码为零但部分收件人投递失败。只记录汇总数。
        if (result is IReadOnlyList<QingTuiProcessReceipt> receipts)
        {
            var failed = 0;
            var unknown = 0;
            foreach (var receipt in receipts)
            {
                if (receipt.Status == QingTuiProcessStatus.Failed)
                    failed++;
                if (receipt.Status == QingTuiProcessStatus.Unknown)
                    unknown++;
            }
            activity.SetTag("zstack.qingtui.process.failed", failed);
            activity.SetTag("zstack.qingtui.process.unknown", unknown);
            if (failed > 0 || unknown > 0)
            {
                activity.SetTag("error.type", failed > 0 ? "DeliveryFailed" : "DeliveryUnknown");
                activity.SetStatus(ActivityStatusCode.Error);
                return;
            }
        }
        activity.SetStatus(ActivityStatusCode.Ok);
    }

    internal static void Fail(Activity? activity, Exception error)
    {
        if (activity?.IsAllDataRequested != true)
            return;

        if (error is OperationCanceledException)
        {
            activity.SetTag("zstack.qingtui.canceled", true);
            return;
        }

        activity.SetStatus(ActivityStatusCode.Error);
        activity.SetTag("error.type", error is QingTuiException ex ? ex.Failure.ToString() : "Unexpected");
        if (error is QingTuiException { ErrorCode: int code })
            activity.SetTag("zstack.qingtui.error_code", code);
    }
}
