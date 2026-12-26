# ZStack.Ids.Redis

为 `ZStack.Ids` 提供 Redis WorkerId 租约。面向 .NET 10 / 11，每个宿主一个发号器。业务发号在本地执行，Redis 负责分配节点并预留允许使用的时间区间。

## 接入宿主

由应用提供 `StackExchange.Redis.IConnectionMultiplexer`，并通过安全的配置源提供连接参数。连接由应用或其 DI 容器持有。

```csharp
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using ZStack.Ids;
using ZStack.Ids.Redis;

builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(redisConfiguration));
builder.Services.AddZStackRedisIds(o =>
{
    o.KeyPrefix = "orders:production";
    o.FirstWorkerId = 0;
    o.LastWorkerId = 63;
    o.LeaseDuration = TimeSpan.FromSeconds(15);
    o.RenewInterval = TimeSpan.FromSeconds(5);
    o.ReuseDelay = TimeSpan.FromSeconds(2);
});
```

宿主 `StartAsync` 成功后注入 `IIdGenerator` 并调用 `NextId()`。将此服务注册在启动时需要发号的其他后台服务之前。也可独立创建 `RedisIdGenerator(connection, options, format)`，手动等待 `StartAsync`，在 `finally` 中调用 `StopAsync` 并释放实例。禁止重复注册、重复启动或自动回退到固定 WorkerId。

- `KeyPrefix` 必填。同一 ID 空间必须使用同一个前缀、逻辑库、Redis 权威节点、纪元和位宽。使用不同前缀不会使生成的 ID 自带命名空间。默认 `Database = -1` 沿用连接配置。Redis Cluster 使用同一哈希标签，逻辑库应为 0。
- `FirstWorkerId` 和 `LastWorkerId` 均包含边界。未设置上界时，默认从起点开始选择位宽内至多 1024 个编号。每个实例在自己的编号范围中随机选取起点并逐个尝试。无可用编号、连接异常或布局不一致均导致启动失败。
- 可选参数 `options` 为 `SnowflakeOptions`，默认 UTC 2024-01-01 起算，节点 10 位，序列 12 位。更换布局前需规划新 ID 空间并核对历史 ID。

## 租约和故障处理

Lua 在主节点原子检查所有者并写入临时租约及时间上界。每次申请使用独立令牌，续租和释放必须匹配令牌。发号以 Redis 授时和本地单调计时器推算时间，不依赖业务机的时区及时钟偏差。

| 项目 | 默认值 | 行为 |
|---|---|---|
| `LeaseDuration` | 15 秒 | Redis 租约 TTL，至少 300 毫秒 |
| `RenewInterval` | 5 秒 | 最小 100 毫秒，至多为租期三分之一。同时用作本地提前停发的安全余量 |
| `ReuseDelay` | 2 秒 | 至少 1 毫秒，附加在最后确认的完整租期之后。即使主动释放也不能提前复用 |

本地使用截止时间从发出申请或续租请求开始计算，默认最迟 10 秒停止。时间戳进度从响应到达开始计算。续租失败、令牌不匹配、截止时间到达或宿主停止后，`NextId()` 抛出 `InvalidOperationException`，`RedisIdGenerator.WorkerId` 返回 null。外部修改租约需要在续租时才能发现，预留时间区间用于隔离交接前后的编号。过期或迟到的响应不能重新激活实例。业务应停止依赖发号的写入，核对 Redis 状态后重启宿主。短时间重启的服务需为交接期预留空闲编号。

使用支持 Lua 脚本写入与 `TIME` 的 Redis。连接需要在指定前缀内执行脚本及脚本涉及的 `GET`、`HGET`、`HSET`、`PSETEX`、`DEL`。每个前缀保留以下键。

- `zstack:ids:{orders:production}:state` 保存布局和各节点最近预留的时间上界，无自动过期。
- `zstack:ids:{orders:production}:worker:3` 保存当前令牌，带到期时间，仅释放匹配令牌的键。

Redis 应启用可靠持久化、限制写权限并避免键淘汰。不要把租约键和普通缓存一起清空。丢失已确认写入、无协调的主从切换或多主分裂可能破坏唯一性。发生此类情况时先停止所有生产者，核对状态和已用时间区间后再恢复。业务数据库仍应保留唯一约束。
