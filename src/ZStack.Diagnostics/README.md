# ZStack.Diagnostics

在 .NET 10 / 11 中测量同步和异步操作的耗时。包仅引用 `Microsoft.Extensions.Logging.Abstractions`。时钟和日志由各个调用点提供，无需注册全局服务或引入追踪 SDK。

## 只取耗时

```csharp
using ZStack.Diagnostics;

using (PerformanceTracker.CreateScope(elapsed => Console.WriteLine(elapsed.TotalMilliseconds)))
{
    await Task.Yield();
}
```

`CreateScope` 用 `TimeProvider.GetTimestamp` 和 `GetElapsedTime` 按时钟频率换算。默认使用 `TimeProvider.System`，测试可传入 `timeProvider`。首次释放执行回调，重复或并发释放不会再次执行。回调抛出的异常会传给释放方。此入口只计时。

## 结构化日志与追踪

```csharp
using Microsoft.Extensions.Logging;
using ZStack.Diagnostics;

static async Task<int> BuildAsync(ILogger logger, CancellationToken token)
{
    return await logger.MeasureAsync("report.build", async cancellation =>
    {
        await Task.Yield();
        cancellation.ThrowIfCancellationRequested();
        return logger.Measure("report.count", () => 42, LogLevel.Debug);
    }, cancellationToken: token);
}
```

同步操作用 `Measure`，返回 `Task` 或 `Task<T>` 的操作用 `MeasureAsync`。两者会返回委托结果，异常和取消按原调用路径传出。异步入口在令牌已取消时跳过委托，执行中由委托响应令牌。手动计时可用 `using var scope = logger.CreatePerformanceScope("report.build");`，嵌套作用域按创建的逆序释放。

| 入口或执行结果 | 日志字段 `Result` 和活动标签 `zstack.result` | 活动状态 |
|---|---|---|
| 委托正常返回 | `ok` | `Ok` |
| 收到取消且操作抛出 `OperationCanceledException` | `cancelled` | `Unset` |
| 其他异常，包括与调用者取消无关的独立超时 | `error` | `Error` |
| 手动作用域释放 | `completed` | `Unset` |

显式传入可取消的令牌时，只有该令牌已收到取消才将取消异常归为 `cancelled`。同步调用或未传入可取消令牌时检查异常自身携带的令牌。手动作用域无法判断业务代码是否抛错，需要区分成功和失败时使用委托入口。

- 开始事件 ID 为 1，结束事件 ID 为 2。两者共享 `Operation` 和调用时选定的级别，默认为 `Information`。结束事件还包含 `Result` 和 `ElapsedMilliseconds`。选择 `LogLevel.None` 可关闭日志，追踪仍由监听器决定。
- 宿主可订阅 `PerformanceTracker.ActivitySourceName`，值为 `ZStack.Diagnostics`。活动名与操作名一致，类型为 `Internal`。活动继承当前追踪上下文，耗时标签为 `zstack.elapsed_ms`。日志和标签中的耗时使用传入时钟，活动本身的起止时间由运行库记录。
- 操作名使用固定的非敏感名称，最长 128 个字符，仅允许字母、数字、点、连字符和下划线。避免写入用户标识、路径、请求参数、密钥或动态业务数据。字符验证无法判断内容是否敏感。扩展不会采集参数、返回值、异常对象或异常文本。
- 日志扩展隔离日志提供程序、追踪监听器和自定义时钟的故障，优先保留业务结果或原始异常。计时不可用时日志耗时为 `null`，活动省略耗时标签。
