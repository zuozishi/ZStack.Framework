# ZStack.Diagnostics 迁移

[包用法与事件字段](../../src/ZStack.Diagnostics/README.md) · [测试](../../tests/ZStack.Diagnostics.Tests/README.md)

在 .NET 10 / 11 项目引用 `ZStack.Diagnostics`，加入 `using ZStack.Diagnostics;`。应用继续使用自己创建或注入的 `ILogger`，无需配置静态提供程序。

| 旧入口 | 迁移方式 |
|---|---|
| `ZStack.Core.PerformanceTracker.CreateScope(callback)` | 保留 `PerformanceTracker.CreateScope(callback)`，可传入第二个参数 `timeProvider` |
| `new PerformanceTrackerScope(callback)` | 改用 `PerformanceTracker.CreateScope(callback)`。返回 `IDisposable`，首次释放调用回调 |
| `logger.CreateProflierScope(message, args)` | 改为 `logger.CreatePerformanceScope("report.build")`，操作名固定，不传格式化参数 |
| `logger.CreateProflierScope(level, message, args)` | 改为 `logger.CreatePerformanceScope("report.build", level)`。开始和结束均使用相同级别 |
| 需要按成功、失败或取消统计 | 同步用 `logger.Measure`，异步用 `await logger.MeasureAsync`。手动作用域释放只表示 `completed` |

## 校准时间与告警

旧版把 `Stopwatch.ElapsedTicks` 直接传给 `TimeSpan.FromTicks`。当每秒时间戳数与 `TimeSpan.TicksPerSecond` 不一致时，原耗时会失真。新版使用 `TimeProvider.GetElapsedTime` 换算。切换前以已知时长的操作复核各部署环境的慢调用阈值。历史数据缺少原始计时频率时不宜统一按固定倍数换算。

```csharp
using Microsoft.Extensions.Logging;
using ZStack.Diagnostics;

static Task<int> CountAsync(ILogger logger, TimeProvider clock, CancellationToken cancellationToken)
{
    return logger.MeasureAsync("report.count", token =>
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(42);
    }, LogLevel.Debug, clock, cancellationToken);
}
```

原本读取 `Action`、`Time` 或拼接日志文本的查询，应改为使用事件 ID 1 和 2、`Operation`、`Result` 和毫秒数 `ElapsedMilliseconds`。正常结果为 `ok`，异常为 `error`。取消异常在调用者传入的可取消令牌已取消时归为 `cancelled`，未提供可取消令牌时检查异常携带的令牌。令牌未取消的独立超时归为 `error`。事件分类不改变原始异常。

## 接入追踪

在宿主已有的追踪配置中订阅 `PerformanceTracker.ActivitySourceName`，例如在 OpenTelemetry 的 `TracerProviderBuilder` 上调用 `AddSource(PerformanceTracker.ActivitySourceName)`。嵌套作用域按逆序释放。活动标签 `zstack.result` 和 `zstack.elapsed_ms` 与日志对应。只有日志扩展创建活动，纯回调仍由业务代码决定如何使用耗时。

将原来的日志模板改成有限集合中的固定操作名，移除动态参数和用户标识。日志扩展不会向日志或活动传递异常详情和返回值。时钟异常时耗时缺失，日志或监听器故障时遥测可能不完整。业务结果与异常优先保留。单独使用 `CreateScope` 的回调异常仍会向调用者传递，应保持回调可靠。
