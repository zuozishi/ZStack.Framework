import assert from "node:assert/strict";
import { test } from "node:test";
import { buildChatMenuUrl, buildOfflineAppUrl, connectQingTui, takeWebCode } from "./qingtui-web.mjs";

const pageUrl = "https://business.example/page?tag=a%20b&tag=c%2Bd#route";
const signature = { appId: "app", timestamp: 1800000000123, nonceStr: "nonce", signature: "signed" };

function fakeSdk(overrides = {}) {
    return {
        ready(callback) { this.onReady = callback; },
        error(callback) { this.onError = callback; },
        config(options) { this.options = options; this.onReady(); },
        getAuthCode({ success }) { success({ qtCode: "app-code" }); },
        getUserInfo({ success }) { success({ name: "姓名", avatarUrl: "avatar", other: true }); },
        ...overrides
    };
}

function fakeBrowser(href) {
    return {
        location: { href },
        history: {
            state: { test: 1 },
            replaceState(state, _, url) {
                assert.equal(state, this.state);
                href = url;
            }
        },
        get current() { return href; }
    };
}

const connect = (qt, overrides = {}) => connectQingTui({ qt, sign: () => signature, pageUrl, ...overrides });

test("网页授权码只消费一次，保留 URL 原始查询和片段", () => {
    const browser = fakeBrowser("https://business.example/page?tag=a%20b&qt_code=c%2B%3D&tag=c%2Bd#route");
    assert.equal(takeWebCode(browser), "c+=");
    assert.equal(browser.current, pageUrl);
    browser.location.href = browser.current;
    assert.equal(takeWebCode(browser), null);
    for (const query of ["qt_code=", "qt_code=1&qt_code=2"]) {
        const invalid = fakeBrowser("https://business.example/?" + query);
        assert.throws(() => takeWebCode(invalid), /为空或重复/);
        assert.equal(invalid.current, "https://business.example/");
    }
});

test("签名保留原有编码，配置仅传入签名和声明的接口", async () => {
    const qt = fakeSdk();
    let signed;
    const bridge = await connect(qt, {
        sign: async url => {
            signed = url;
            return { ...signature, internal: "ignored" };
        },
        jsApiList: ["getAuthCode", "getUserInfo", "getAuthCode"]
    });
    assert.equal(signed, "https://business.example/page?tag=a%20b&tag=c%2Bd");
    assert.deepEqual(qt.options, { ...signature, jsApiList: ["getAuthCode", "getUserInfo"] });
    assert.equal(await bridge.getAuthCode(), "app-code");
    assert.deepEqual(await bridge.getUserInfo(), { name: "姓名", avatarUrl: "avatar" });
    await assert.rejects(bridge.ajax("https://business.example/api"), /无法使用/);
});

test("网页地址、SDK 或签名参数不符合约定时不进入配置", async () => {
    const qt = fakeSdk();
    await assert.rejects(connect(null), TypeError);
    for (const url of ["http://business.example", "https://name@host.example", "invalid", pageUrl + "\\"]) {
        await assert.rejects(connect(qt, { pageUrl: url }), TypeError);
    }
    await assert.rejects(connect(qt, { pageUrl: "https://business.example/?qt_code=secret" }), /请先读取/);
    await assert.rejects(connect(qt, { sign: () => ({ ...signature, timestamp: null }) }), /签名响应不完整/);
    await assert.rejects(connect(qt, { sign() { throw new Error("sensitive"); } }), /^Error: 获取页面签名失败。$/);
    assert.equal(qt.options, undefined);
});

test("ready 与 error 同步到达时拒绝使用，晚到的失败也阻止继续调用", async () => {
    for (const order of [["onError", "onReady"], ["onReady", "onError"]]) {
        const qt = fakeSdk({ config() { for (const notify of order) this[notify](); } });
        await assert.rejects(connect(qt), /调用失败/);
    }
    const qt = fakeSdk();
    const bridge = await connect(qt);
    qt.onError();
    await assert.rejects(bridge.getAuthCode(), /无法使用/);
});

test("SDK 未响应、取消或授权码为空时不返回身份", async () => {
    await assert.rejects(connect(fakeSdk({ config() {} }), { timeoutMs: 5 }), /未及时响应/);
    const cancelled = await connect(fakeSdk({ getAuthCode({ cancel }) { cancel(); } }));
    await assert.rejects(cancelled.getAuthCode(), /调用失败/);
    const empty = await connect(fakeSdk({ getAuthCode({ success }) { success({}); } }));
    await assert.rejects(empty.getAuthCode(), /缺少轻推授权码/);
});

test("离线 GET 和 POST 经 qt.ajax 转发，只访问明确的业务来源", async () => {
    const calls = [];
    const bridge = await connect(fakeSdk({
        ajax({ success, fail, cancel, ...request }) {
            calls.push(request);
            success({ statusCode: 200, result: { id: calls.length } });
        }
    }), { jsApiList: ["ajax"], apiOrigins: ["https://api.example"] });
    const url = "https://api.example/api";
    assert.deepEqual(await bridge.ajax(url, { method: "POST", headers: { test: "value" }, data: { input: 1 } }), { id: 1 });
    assert.deepEqual(calls[0], { url, type: "post", header: { test: "value" }, data: { input: 1 }, dataType: "json" });
    assert.deepEqual(await bridge.ajax("https://business.example/read"), { id: 2 });
    assert.equal(calls[1].type, "get");
    await assert.rejects(bridge.ajax(url, { method: "DELETE" }), TypeError);
    await assert.rejects(bridge.ajax("https://api.example.invalid/"), TypeError);
    await assert.rejects(bridge.ajax("https://api.example/api#fragment"), TypeError);
    assert.equal(calls.length, 2);
});

test("离线失败不传出原始错误，也不重试写请求", async () => {
    let calls = 0;
    const bridge = await connect(fakeSdk({
        ajax({ success, fail }) {
            calls++;
            if (calls === 1) fail({ errMsg: "sensitive" });
            else success({ statusCode: 500, result: "sensitive" });
        }
    }), { jsApiList: ["ajax"] });
    await assert.rejects(bridge.ajax("https://business.example/api", { method: "POST" }), /^Error: 轻推客户端调用失败。$/);
    await assert.rejects(bridge.ajax("https://business.example/api"), /^Error: 轻推离线请求未成功。$/);
    assert.equal(calls, 2);
});

test("离线包 ID 与菜单参数追加到查询串，保留原有编码和片段", () => {
    assert.equal(buildOfflineAppUrl(pageUrl, "A+B"), pageUrl.replace("#", "&offline_app_id=A%2BB#"));
    assert.throws(() => buildOfflineAppUrl("https://business.example/?offline_app_id=old", "new"), TypeError);
    const link = buildChatMenuUrl(pageUrl, { platform: "desktop", mode: "dialog", width: 640, height: 480 });
    assert.equal(link, pageUrl.replace("#", "&mode=dialog&width=640&height=480#"));
    for (const mode of ["sidebar", "internal_browser", "external_browser", "dialog"]) {
        const href = buildChatMenuUrl("http://business.example/", { platform: "desktop", mode });
        assert.equal(href, "http://business.example/?mode=" + mode);
    }
    for (const mode of ["dialog", "fullscreen"]) {
        const href = buildChatMenuUrl("https://business.example/path&", { platform: "mobile", mode });
        assert.equal(href, "https://business.example/path&?mode=" + mode);
    }
});

test("菜单终端、重复参数和尺寸校验", () => {
    const dialog = { platform: "desktop", mode: "dialog" };
    for (const url of ["ftp://business.example/", "/relative", "https://business.example/?mode=dialog",
        "https://business.example/?%6Dode=sidebar", "https://business.example/?Width=640"]) {
        assert.throws(() => buildChatMenuUrl(url, dialog), TypeError);
    }
    assert.throws(() => buildChatMenuUrl(pageUrl, { platform: "mobile", mode: "sidebar" }), TypeError);
    assert.throws(() => buildChatMenuUrl(pageUrl, { platform: "desktop", mode: "fullscreen" }), TypeError);
    assert.throws(() => buildChatMenuUrl(pageUrl, { platform: "mobile", mode: "dialog", width: 640, height: 480 }), RangeError);
    for (const [width, height] of [[329, 240], [330, 239], [1040, 756], [1039, 757], [330], [330, 240.5]]) {
        assert.throws(() => buildChatMenuUrl(pageUrl, { ...dialog, width, height }), RangeError);
    }
    for (const [width, height] of [[330, 240], [1039, 756]]) {
        assert.ok(buildChatMenuUrl(pageUrl, { ...dialog, width, height }));
    }
});

test("入口 URL 长度计入新增参数，最大为 512 字符", () => {
    const url = "https://business.example/".padEnd(512 - "?mode=dialog".length, "a");
    const dialog = { platform: "desktop", mode: "dialog" };
    assert.equal(buildChatMenuUrl(url, dialog).length, 512);
    assert.throws(() => buildChatMenuUrl(url + "b", dialog), RangeError);
});
