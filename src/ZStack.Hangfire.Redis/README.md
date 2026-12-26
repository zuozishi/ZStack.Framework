# ZStack.Hangfire.Redis

在 .NET 10 或 .NET 11 宿主中使用 Redis 保存 Hangfire 任务。包引用 `ZStack.Hangfire`、`Hangfire.Redis.StackExchange` 和 `StackExchange.Redis`。

## 接入

使用连接串 `ConnectionStrings__Jobs`，例如本机专用实例 `127.0.0.1:6379,defaultDatabase=3`。有凭据时由机密配置提供完整连接串。

```csharp
using Microsoft.Extensions.Configuration;
using ZStack.Hangfire;
using ZStack.Hangfire.Redis;

var connection = builder.Configuration.GetConnectionString("Jobs")
    ?? throw new InvalidOperationException("缺少任务库连接串。");
builder.Services.AddZStackHangfireRedis(connection, builder.Configuration.GetSection("Hangfire"),
    options => options.Prefix = "orders:jobs:");
```

这一步已完成存储与客户端注册。仅执行节点需要再调用 `AddZStackJob<T>()` 和 `AddZStackHangfireServer()`。使用进度条或 Serilog 时，在存储注册后追加相应扩展。

- 首次解析存储时创建宿主专用的 Redis 连接，容器释放时关闭。缓存或发号器注册的默认 `IConnectionMultiplexer` 不受影响。需要使用已有连接时，仍可改用核心包的 `AddZStackHangfire` 工厂。
- 默认数据库取自连接串的 `defaultDatabase`，未指定时为 0。可通过原生 `RedisStorageOptions.Db` 覆盖。配置非空的 `Prefix`，同一组提交端、Worker 和管理页使用相同 DB 和前缀。不同应用、测试和生产环境分别隔离。
- 使用前核对 Redis 的持久化和淘汰设置。切换 DB 或前缀不会自动搬迁已入队、延迟和周期任务。
