# 轻推智能助理 Socket.IO 服务端示例

这个独立 Node.js 示例通过调用方传入的 [轻推消息代理 SDK](https://www.qingtui.com/devdoc/docs/zhi-neng-zhu-li-kai-fa/js-sdk-zhi-nan/) 订阅事件。应用也可选择 [.NET HTTP 事件回调](../../src/ZStack.QingTui.AspNetCore/README.md)。请在目标环境确认代理已启用，并为同一事件指定一个接收方。连接数、权限和企业范围由部署方核对。

## 离线验证

使用 Node.js 22 或以上版本。测试中的 SDK 是进程内替身，没有网络请求或真实消息发送。

```powershell
node --test samples/QingTuiAssistant/assistant.test.mjs
```

## 由服务端宿主接入

`createAssistant` 的第一个参数是宿主已审核的本地 `QingtuiSocketClient` 构造器。SDK 及 `socket.io-client` 由宿主按官方说明提供。不要在浏览器、前端构建或远程脚本中放入密钥。示例不会下载或加载第三方代码。创建实例无网络副作用，调用 `start()` 才建立连接。

```js
import { createAssistant } from "./assistant.mjs";

export function buildAssistant(QingtuiSocketClient, inbox, metrics) {
    return createAssistant(QingtuiSocketClient, {
        appid: process.env.QINGTUI_APP_ID,
        appsecret: process.env.QINGTUI_APP_SECRET,
        domainId: process.env.QINGTUI_DOMAIN_ID,
        serverUrl: process.env.QINGTUI_SOCKET_URL,
        openUrl: process.env.QINGTUI_OPEN_URL,
        eventType: "event",
        maxReconnectAttempts: 5,
        reconnectInterval: 5000,
        heartbeatInterval: 25000,
        heartbeatTimeout: 5000,
        onMessage: event => inbox.storeOnce(event.app_id, event.domain_id, event.event_id, event),
        onStatus: name => metrics.increment(name)
    });
}
```

- `serverUrl` 和 `openUrl` 仅接受可信 HTTPS 地址，省略 `openUrl` 时沿用代理地址。配置是服务端信任边界。凭据、代理配置和 SDK 原始事件均不得写入日志。`onStatus` 只给出状态名。
- 在宿主启动时 `await bot.start()`，由 SDK 负责心跳和重连。`authenticated` 后才允许收发。关闭时 `await bot.stop()` 停止新投递，等待已登记的处理和发送任务结束，再断开并销毁连接。在处理器中设置业务超时，避免从处理器内部等待停止。停止或首次连接失败后如需启动，请重新创建实例。
- 关闭 SDK 的 `autoAck`。`event_callback` 必须匹配应用和企业并有 `event_id`。处理委托成功返回后发送成功确认，返回 `false` 或抛出异常时发送失败确认。并发重复投递只执行一次处理，重投或重启由应用持久化收件箱保证幂等。若已持久化过同一事件，处理器应返回成功。`eventType: "action"` 用于独立的交互通知订阅，仍要求 `app_id` 和 `domain_id` 匹配，不为普通交互通知发送事件确认。
- 主动发送需显式调用 `await bot.send("text", { sendType: "single", recipient: openId }, { content: text })`。`mass` 对应 1 至 50 个不同的 OpenID，`channel` 对应群聊 ID，`service` 表示全部关注者且不得传接收人。消息类型及正文遵循 SDK。调用者应检查平台回执，超时或异常时先核实结果，示例不会自动重发。

当前只验证了公开接口约定和离线生命周期。真实消息代理、目标 SDK 版本、交互通知载荷及鉴权仍需在获授权的专用环境验证。
