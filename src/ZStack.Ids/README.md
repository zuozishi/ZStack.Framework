# ZStack.Ids

在独立进程或 .NET 10 / 11 宿主内生成正 `long` 型雪花 ID。包不引用 ORM、Web 或 Redis。手工分配 WorkerId 时，运维方必须保证每个编号同一时刻只有一个生产者。

## 使用固定 WorkerId

```csharp
using ZStack.Ids;

var ids = new SnowflakeIdGenerator(workerId: 3);
long id = ids.NextId();
```

使用依赖注入时，将同一宿主的所有请求、后台任务和数据库客户端接到同一个 `IIdGenerator`。每个服务容器独立创建单例。并发调用共享该实例中的序列。

```csharp
using Microsoft.Extensions.DependencyInjection;
using ZStack.Ids;

var layout = new SnowflakeOptions
{
    Epoch = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
    WorkerIdBits = 10,
    SequenceBits = 12
};
builder.Services.AddZStackIds(workerId: 3, options: layout);
```

由构造函数注入 `IIdGenerator`，调用 `NextId()`。固定模式默认使用 `TimeProvider.System`。测试可通过构造函数的 `timeProvider` 参数或服务容器中的 `TimeProvider` 设置时钟。

## 布局和边界

- 最高符号位为 0，余下 63 位从高到低依次为相对纪元的毫秒数、节点号和序列。默认布局为 41 / 10 / 12，节点为 0 至 1023，每节点每毫秒至多 4096 个序号。纪元时刻的节点 0 跳过 ID 0。使用 `layout.Decode(id)` 还原 UTC 时间、节点和序列。
- 纪元必须对齐毫秒。节点位和序列位各为 1 至 22，合计至多 31。增加节点或序列位会缩短可用时间范围。时间戳超出范围时拒绝发号。
- 发生时钟回拨时拒绝发号，时间恢复到最近一次发号的毫秒后继续使用当时的序列。序列用尽时等待下一毫秒，默认 `SequenceWaitTimeout` 为 20 毫秒，设为零则立即失败，最长可设为 1 秒。失败时抛出 `InvalidOperationException`，调用方应中止本次写入或稍后重试。
- 同一个 ID 空间的所有生产者必须使用相同纪元和位宽。固定模式没有持久化上次时间戳，重启、切换主机或重用 WorkerId 前必须确认新生产者的时间已严格超过旧生产者最后使用的毫秒。不能保证这一点时使用带租约的 `ZStack.Ids.Redis`。不要把同一编号同时交给固定模式和租约模式。
- 旧版 Yitter 生成器和供应商的全局配置不会自动继承。迁移既有数据前，核对 ID 范围、时间基准、位宽及历史生产者，确保没有冲突后再切换。不要在未协调的情况下替换布局或给另一实例重复配置同一个编号。
