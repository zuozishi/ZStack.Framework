const text = value => typeof value === "string" && value.trim().length > 0;

function address(value, allowHttp = false) {
    if (text(value) && /^https?:\/\//i.test(value) && !/[\s\\\u0000-\u001f]/u.test(value)) {
        try {
            const url = new URL(value);
            if (!url.username && !url.password && (allowHttp || url.protocol === "https:")) return url;
        } catch {
            // URL 可能携带一次性授权码，不向调用方传递浏览器的原始异常。
        }
    }
    throw new TypeError("请检查网页地址和协议。");
}

// 在签名前移除一次性授权码。其他业务参数保留原始顺序、编码和片段。
export function takeWebCode(browser = globalThis.window) {
    const href = browser.location.href;
    const codes = address(href).searchParams.getAll("qt_code");
    if (!codes.length) return null;

    const [base] = href.split("#", 1);
    const split = base.indexOf("?");
    const remaining = base.slice(split + 1).split("&").filter(pair => !new URLSearchParams(pair).has("qt_code"));
    const clean = base.slice(0, split) + (remaining.length ? "?" + remaining.join("&") : "") + href.slice(base.length);
    browser.history.replaceState(browser.history.state, "", clean);
    if (codes.length !== 1 || !text(codes[0])) throw new Error("轻推网页授权码为空或重复。");
    return codes[0];
}

function callbackTask(start, timeoutMs) {
    return new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error("轻推客户端未及时响应。")), timeoutMs);
        function success(value) {
            clearTimeout(timer);
            resolve(value);
        }
        function fail() {
            clearTimeout(timer);
            reject(new Error("轻推客户端调用失败。"));
        }
        try {
            start({ success, fail, cancel: fail });
        } catch {
            fail();
        }
    });
}

// qt 由页面传入。sign 只调用应用自己的签名端点，服务端必须校验页面来源。
export async function connectQingTui({
    qt, sign, pageUrl = globalThis.location?.href, jsApiList = ["getAuthCode"],
    apiOrigins = [], timeoutMs = 10000
}) {
    const page = address(pageUrl);
    if (page.searchParams.has("qt_code")) throw new Error("请先读取并移除网页授权码。");
    if (!["config", "ready", "error"].every(key => typeof qt?.[key] === "function")
        || typeof sign !== "function" || !Array.isArray(jsApiList) || !Array.from(jsApiList).every(text)
        || !Number.isSafeInteger(timeoutMs) || timeoutMs < 1 || timeoutMs > 2147483647) {
        throw new TypeError("请检查轻推 SDK、签名函数、接口列表和超时设置。");
    }

    const apis = new Set(jsApiList);
    const origins = new Set([page.origin]);
    for (const entry of apiOrigins) {
        const uri = address(entry);
        if (uri.pathname !== "/" || uri.search || uri.hash) throw new TypeError("仅配置 HTTPS 来源。");
        origins.add(uri.origin);
    }

    let signed;
    try {
        signed = await sign(pageUrl.split("#", 1)[0]);
    } catch {
        throw new Error("获取页面签名失败。");
    }
    const { appId, timestamp, nonceStr, signature } = signed ?? {};
    if (![appId, nonceStr, signature].every(text) || !Number.isSafeInteger(timestamp) || timestamp <= 0) {
        throw new Error("轻推签名响应不完整。");
    }

    let failed = false;
    await callbackTask(({ success, fail }) => {
        qt.error(() => {
            failed = true;
            fail();
        });
        // SDK 鉴权失败也会触发 ready。让同一轮通知中的 error 优先生效。
        qt.ready(() => queueMicrotask(() => failed ? fail() : success()));
        qt.config({ appId, timestamp, nonceStr, signature, jsApiList: [...apis] });
    }, timeoutMs);

    async function invoke(name, options = {}) {
        if (failed || !apis.has(name) || typeof qt[name] !== "function") {
            throw new Error("当前页面无法使用此轻推接口。");
        }
        const result = await callbackTask(callbacks => qt[name]({ ...options, ...callbacks }), timeoutMs);
        if (failed) throw new Error("轻推页面鉴权失败。");
        return result;
    }

    return {
        async getAuthCode() {
            const res = await invoke("getAuthCode");
            if (!text(res?.qtCode)) throw new Error("缺少轻推授权码。");
            return res.qtCode;
        },

        async getUserInfo() {
            const res = await invoke("getUserInfo");
            if (!text(res?.name)) throw new Error("缺少轻推公开用户资料。");
            return { name: res.name, avatarUrl: res.avatarUrl };
        },

        async ajax(url, { method = "GET", headers = {}, data = {} } = {}) {
            const uri = address(url);
            if (!origins.has(uri.origin) || uri.hash || !text(method) || !/^(get|post)$/i.test(method)) {
                throw new TypeError("请使用已登记的接口来源和 GET 或 POST 方法。");
            }
            const res = await invoke("ajax", { url, type: method.toLowerCase(), header: headers, data, dataType: "json" });
            if (!Number.isInteger(res?.statusCode) || res.statusCode < 200 || res.statusCode >= 300) {
                throw new Error("轻推离线请求未成功。");
            }
            return res.result;
        }
    };
}

function append(url, params, reserved) {
    for (const key of url.searchParams.keys()) {
        if (reserved.includes(key.toLowerCase())) throw new TypeError("入口链接已含保留参数。");
    }
    const [base] = url.href.split("#", 1);
    const query = base.indexOf("?");
    const separator = query < 0 ? "?" : query === base.length - 1 || base.endsWith("&") ? "" : "&";
    return base + separator + new URLSearchParams(params) + url.href.slice(base.length);
}

export function buildOfflineAppUrl(url, offlineAppId) {
    if (!text(offlineAppId)) throw new TypeError("请提供离线包 ID。");
    return append(address(url), { offline_app_id: offlineAppId }, ["offline_app_id"]);
}

export function buildChatMenuUrl(url, { platform, mode, width, height }) {
    const modes = platform === "desktop" ? ["dialog", "sidebar", "internal_browser", "external_browser"]
        : platform === "mobile" ? ["dialog", "fullscreen"] : [];
    if (!modes.includes(mode)) throw new TypeError("该终端不支持此打开方式。");
    const params = { mode };
    if (width !== undefined || height !== undefined) {
        if (platform !== "desktop" || mode !== "dialog"
            || !Number.isInteger(width) || width < 330 || width > 1039
            || !Number.isInteger(height) || height < 240 || height > 756) {
            throw new RangeError("桌面弹窗宽度范围为 330–1039，高度范围为 240–756，需同时填写。");
        }
        Object.assign(params, { width, height });
    }

    const result = append(address(url, true), params, ["mode", "width", "height"]);
    if (result.length > 512) throw new RangeError("入口链接不能超过 512 个字符。");
    return result;
}
