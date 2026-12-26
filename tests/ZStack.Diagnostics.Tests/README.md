# ZStack.Diagnostics.Tests

在仓库根目录运行双目标测试。

```powershell
dotnet test tests/ZStack.Diagnostics.Tests/ZStack.Diagnostics.Tests.csproj -c Release
```

`TimingTests` 使用不同频率的独立时钟，覆盖时间换算、嵌套和并发释放。`PerformanceLoggerTests` 在进程内记录结构化日志与活动，验证嵌套、取消和独立超时、敏感字段隔离、级别过滤，以及时钟、日志提供程序和监听器抛错时的业务结果。不需要外部日志或追踪服务。
