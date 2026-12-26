# 通用缓存

应用通过 `IZStackCache` 读写 JSON 快照。Console 示例缓存批次生成时间，Web API 的 `GET /api/examples/cache` 返回缓存的生成时间。相同前缀和键会共享数据，示例不接受外部指定的键。

内存模式可直接运行。Redis 模式启动前需要为 `Cache__Prefix` 设定应用、环境和契约版本组成的独立前缀，例如 `orders-dev-v1`，再通过机密配置提供 `ConnectionStrings__Cache`。本机专用实例可使用 `127.0.0.1:6379,defaultDatabase=0`。请勿提交口令。

使用 `await cache.SearchKeysAsync("example:*", limit: 20, cancellationToken: ct)` 查找当前前缀下的业务键。模式支持 `*` 和 `?`。存储键名为 `<Prefix>:<业务键>`，请避免在键中包含机密数据。搜索不延长有效期。

默认寿命为 300 秒，按需设置 `Cache__LifetimeSeconds` 和 `Cache__SlidingSeconds`。滑动时限不得超过寿命。同一宿主的并发调用按键合并，回源失败可重试。每个键固定使用一种 JSON 契约。不要用普通缓存保存凭据或分布式租约。
