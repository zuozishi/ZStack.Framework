using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SqlSugar;

namespace ZStack.SqlSugar;

internal sealed class CommandDiagnostics(string source, ILogger? logger)
{
    private static readonly ActivitySource Activities = new("SqlSugar");
    private long _started;
    private string? _operation;
    private Activity? _activity;

    public void Attach(SqlSugarClient client)
    {
        client.Aop.OnLogExecuting = (_, _) => Start(client.Ado.SqlExecuteType.ToString());
        client.Aop.OnLogExecuted = (_, _) => Complete(true);
        client.Aop.OnError = _ => Complete(false);
    }

    private void Start(string operation)
    {
        _started = Stopwatch.GetTimestamp();
        _operation = operation;
        _activity = Activities.StartActivity("SqlSugar.Command", ActivityKind.Client);
        _activity?.SetTag("db.namespace", source);
        _activity?.SetTag("db.operation.name", operation);
    }

    private void Complete(bool success)
    {
        if (_operation is not { } operation)
        {
            return;
        }

        var duration = Stopwatch.GetElapsedTime(_started);
        using var activity = _activity;
        _operation = null;
        _activity = null;
        activity?.SetStatus(success ? ActivityStatusCode.Ok : ActivityStatusCode.Error);
        // 绝不把 SQL、参数、异常对象或连接字符串传给日志和追踪。
        logger?.Log(success ? LogLevel.Debug : LogLevel.Warning,
            "SqlSugar {Operation} {Source} 耗时 {ElapsedMs} ms，成功 {Success}",
            operation, source, duration.TotalMilliseconds, success);
    }
}
