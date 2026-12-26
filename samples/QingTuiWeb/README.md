# 轻推网页接入示例

[qingtui-web.mjs](qingtui-web.mjs) 是独立的浏览器 ES 模块。应用页面提供轻推 JS SDK、签名和登录回调。导入模块不会加载远程脚本、发出请求或改写页面地址。

## 网页授权和 JS 签名

服务端在 [ZStack.QingTui](../../src/ZStack.QingTui/README.md) 对应客户端配置 `TrustedWebOrigins`，同时在轻推后台登记安全域名。按目标客户端版本加载[官方 JS SDK](https://www.qingtui.com/devdoc/docs/ke-hu-duan-api/kuai-su-kai-shi/)。如使用[网页授权登录](https://www.qingtui.com/devdoc/docs/wang-ye-ying-yong-kai-fa/wang-ye-deng-lu/)，由服务端调用 `client.GetAuthorizationUri(redirectUri)` 生成入口。回调地址由宿主选择，校验登录请求与当前会话的关联。

下面的 `signPage` 和 `exchangeCode` 都由业务应用实现，传入的 `qt` 可以是页面提供的 `window.qt`。仅调用网页授权时可单独使用 `takeWebCode()`，无需初始化 SDK。

```js
import { connectQingTui, takeWebCode } from "./qingtui-web.mjs";

export async function startPage(qt, signPage, exchangeCode) {
    const code = takeWebCode();
    if (code !== null) await exchangeCode(code);

    const bridge = await connectQingTui({
        qt,
        sign: signPage,
        jsApiList: ["getAuthCode", "getUserInfo"]
    });
    if (code === null) await exchangeCode(await bridge.getAuthCode());
    return bridge.getUserInfo();
}
```

- `takeWebCode()` 读取 `qt_code` 并调用 `history.replaceState` 从当前地址移除它，保留其他参数的顺序、已有转义和片段。缺少该参数返回 `null`，重复或空白值报错。在页面签名和引入第三方资源前尽早处理此回调。
- `exchangeCode(code)` 通过受保护的业务端点把一次性授权码交给 `client.GetLoginUserInfoAsync(code, cancellationToken)`。由宿主创建登录会话。兑换失败后重新发起授权，避免重发同一授权码。`getUserInfo()` 仅提供前端显示资料，服务端身份以授权码兑换结果为准。
- `signPage(url)` 请求服务端 `client.GetJsSignatureAsync(url, cancellationToken)`，返回含 `appId`、`timestamp`、`nonceStr`、`signature` 的对象。服务端校验来源和请求权限，保留页面原始 URL 到 `#` 前的内容。不要传回 AppSecret、访问令牌或 JS Ticket。
- [基础接口](https://www.qingtui.com/devdoc/docs/ke-hu-duan-api/ji-chu-jie-kou/)需客户端支持，按需加入 `jsApiList`。模块同时处理 `qt.ready` 和 `qt.error`。`timeoutMs` 默认 10000 毫秒，仅限等待 SDK 回调。宿主负责签名和登录端点的超时设置。

## 离线轻应用

[离线应用文档](https://www.qingtui.com/devdoc/docs/wang-ye-ying-yong-kai-fa/li-xian-ying-yong/)要求企业开通离线包能力。`buildOfflineAppUrl` 可生成带离线包 ID 的入口。移动端通过 `qt.ajax` 转发业务请求，支持 GET 和 POST，使用前在页面配置中声明 `ajax`。调用需要网络时仍可能失败，宿主应处理不可达状态。

```js
import { buildOfflineAppUrl, connectQingTui } from "./qingtui-web.mjs";

export function offlineEntry(id) {
    return buildOfflineAppUrl("https://app.example/inventory", id);
}

export async function readAssets(qt, signPage) {
    const bridge = await connectQingTui({
        qt,
        sign: signPage,
        jsApiList: ["ajax"],
        apiOrigins: ["https://api.example"]
    });
    return bridge.ajax("https://api.example/assets", { data: { page: 1 } });
}
```

默认只允许当前 HTTPS 来源，其他可信业务来源由 `apiOrigins` 显式指定。离线页的签名与会话回调也应使用该环境支持的宿主通信方式。`ajax` 返回成功响应的 `result`。超时只表示页面停止等待，客户端发出的写请求可能已生效，模块不会自动重发。

## 聊天框「+」入口

按[官方配置说明](https://www.qingtui.com/devdoc/docs/wang-ye-ying-yong-kai-fa/pei-zhi-jia-hao-cai-dan/)为桌面端和移动端分别选择打开方式。入口需提供完整 HTTP 或 HTTPS 地址，优先使用 HTTPS。最终 URL 最长 512 字符，原始 URL 避免携带 `mode`、`width` 或 `height`。

```js
import { buildChatMenuUrl } from "./qingtui-web.mjs";

const page = "https://app.example/orders?view=detail";
const desktop = buildChatMenuUrl(page, {
    platform: "desktop", mode: "dialog", width: 640, height: 480
});
const mobile = buildChatMenuUrl(page, { platform: "mobile", mode: "fullscreen" });
```

桌面端支持 `dialog`、`sidebar`、`internal_browser` 和 `external_browser`。移动端支持 `dialog` 与 `fullscreen`。只有桌面弹窗能设置尺寸，宽 330–1039、高 240–756，必须同时为整数。使用桌面内嵌方式时请按官方说明核对页面实际的 COEP、CORP 和 CSP 响应头，将允许嵌入的来源限制在可信宿主内。

## 本地验证

在仓库根目录运行，无需安装 npm 包。

```powershell
node --test samples/QingTuiWeb/qingtui-web.test.mjs
```

用例通过假 SDK 和模拟浏览器验证回调、菜单参数、一次性授权码提取及离线请求转发，不涉及真实登录、轻推客户端、企业系统或离线包发布。
