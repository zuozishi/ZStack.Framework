# 订单响应与业务错误

`GET /api/health` 始终返回原始 JSON。启动后请求 `GET /api/orders/1`、`/api/orders/0`、`/api/orders/2`，分别对应成功、编号校验失败和找不到订单。三个请求的 HTTP 状态依次为 200、400 和 404。

| 生成选项 | 订单成功时 | 订单不存在时 |
|---|---|---|
| `--exceptions` | 原始订单 | Problem Details 的 `code` 为 10001，`detail` 为公开提示 |
| `--unify-result` | 订单在 `result` 中 | `success` 为 false，`code` 为 404 |
| 同时启用 | 订单在 `result` 中 | `success` 为 false，`code` 为 10001，`message` 为公开提示 |

`AddZStackExceptions()` 包含默认 Problem Details 注册。用 `throw Oops.Business(10001, "Order not found", 404)` 明确指定可公开的提示。诊断内容只传给 `innerException`，不要将内部异常消息或输入值拼接到提示中。

`AddZStackUnifyResult()` 只处理显式选择的端点。订单控制器已标记 `[UnifyResult]`，需要保留某个操作的原始响应时添加 `[NonUnify]`。Minimal API 可在映射后调用 `.WithZStackUnifyResult()`。可通过 `HttpContext.SetUnifyResultExtras(new { page, total })` 为当前请求附加分页数据。

运行 `dotnet test` 检查上述契约。修改公开响应前，请先核对调用方使用的字段。
