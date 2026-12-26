import { versions } from "node:process";

const nonempty = value => typeof value === "string" && value.trim().length > 0;
const isObject = value => value !== null && typeof value === "object" && !Array.isArray(value);

function endpoint(value) {
    if (nonempty(value) && URL.canParse(value)) {
        const url = new URL(value);
        if (url.protocol === "https:" && !url.username && !url.password && !url.search && !url.hash) {
            return url.href.replace(/\/$/, "");
        }
    }
    throw new TypeError("请提供可信的 HTTPS 服务地址。");
}

function envelope(type, target, body) {
    if (!["text", "image", "file", "textCard", "keyValue", "card", "news", "todo"].includes(type)
        || !isObject(body) || !isObject(target) || !Object.hasOwn(target, "sendType")) {
        throw new TypeError("请确认类型、接收范围和消息正文。");
    }
    const { sendType, recipient } = target;
    const message = { message: body };
    if (sendType === "single" && nonempty(recipient)) {
        message.to_user = recipient;
    } else if (sendType === "mass" && Array.isArray(recipient)
        && recipient.length > 0 && recipient.length <= 50
        && Array.from(recipient).every(nonempty) && new Set(recipient).size === recipient.length) {
        message.to_users = [...recipient];
    } else if (sendType === "channel" && nonempty(recipient) && type !== "todo") {
        message.channel_id = recipient;
    } else if (sendType !== "service" || Object.keys(target).length !== 1
        || ["todo", "textCard", "keyValue"].includes(type)) {
        throw new TypeError("消息不支持此接收范围或接收人无效。");
    }
    return { type, sendType, message };
}

// 只在 start() 中实例化调用方提供的本地 SDK，模块加载和创建对象均无网络操作。
export function createAssistant(QingtuiSocketClient, {
    appid, appsecret, domainId, serverUrl, openUrl = serverUrl, eventType = "event",
    heartbeatInterval = 25000, heartbeatTimeout = 5000, maxReconnectAttempts = 5, reconnectInterval = 5000,
    onMessage, onStatus = () => {}
}) {
    if (!versions.node || typeof window !== "undefined") throw new Error("仅限 Node.js 服务端。");
    if (typeof QingtuiSocketClient !== "function" || typeof onMessage !== "function" || typeof onStatus !== "function"
        || !nonempty(appid) || !nonempty(appsecret) || !nonempty(domainId) || !["event", "action"].includes(eventType)
        || ![heartbeatInterval, heartbeatTimeout, reconnectInterval].every(n => Number.isSafeInteger(n) && n > 0)
        || !Number.isSafeInteger(maxReconnectAttempts) || maxReconnectAttempts < 0) {
        throw new TypeError("请核对应用、企业、处理函数和连接配置。");
    }
    const config = {
        appid, appsecret, eventType, serverUrl: endpoint(serverUrl), openUrl: endpoint(openUrl),
        heartbeatInterval, heartbeatTimeout, maxReconnectAttempts, reconnectInterval,
        autoAck: false, debug: false
    };
    const pending = new Set();
    const inFlight = new Map();
    const stopped = Promise.withResolvers();
    let client, starting, stopping;
    let authenticated = false;

    function status(name) {
        // 永远不把 SDK 原始错误、认证结果、tokenUpdate 内容传给日志。
        try { Promise.resolve(onStatus(name)).catch(() => {}); } catch { /* 状态通知不影响确认 */ }
    }

    async function handle(message) {
        try {
            return await onMessage(message) !== false;
        } catch {
            return false;
        }
    }

    async function receive(message) {
        const event = message?.type === "event_callback";
        const id = event && message.event_id;
        if (!isObject(message) || (event && !nonempty(id))) {
            status("invalidMessage");
            return;
        }
        let ok = false;
        if (message.app_id === appid && message.domain_id === domainId
            && (event ? eventType === "event" && isObject(message.event) : eventType === "action")) {
            if (event) {
                if (!inFlight.has(id)) {
                    const work = handle(message).finally(() => inFlight.delete(id));
                    inFlight.set(id, work);
                }
                ok = await inFlight.get(id);
            } else {
                ok = await handle(message);
            }
        }
        if (!ok) status("rejected");
        if (event) {
            try {
                await client.sendAck(id, ok);
            } catch {
                status("ackFailed");
            }
        }
    }

    function track(task) {
        pending.add(task);
        task.then(() => pending.delete(task), () => pending.delete(task));
        return task;
    }

    function start() {
        if (stopping) return Promise.reject(new Error("实例已经停止。"));
        starting ??= Promise.resolve().then(async () => {
            if (stopping) throw new Error("实例已经停止。");
            try {
                client = new QingtuiSocketClient(config);
                for (const name of ["connected", "authenticated", "disconnected", "reconnected",
                    "heartbeatTimeout", "tokenUpdate", "error"]) {
                    client.on(name, () => {
                        if (stopping) return;
                        if (name === "authenticated") authenticated = true;
                        if (name === "disconnected") authenticated = false;
                        status(name);
                    });
                }
                client.on("message", message => {
                    if (authenticated && !stopping) {
                        track(receive(message).catch(() => status("rejected")));
                    }
                });
                // 部分 SDK 在握手时被销毁不会再完成 connect()。
                await Promise.race([client.connect(), stopped.promise]);
                if (stopping) throw new Error("实例已经停止。");
            } catch {
                await stop();
                throw new Error("轻推消息代理连接失败。");
            }
        });
        return starting;
    }

    async function send(type, target, body) {
        if (!authenticated || stopping) throw new Error("轻推消息代理尚未认证或已经停止。");
        const payload = envelope(type, target, body);
        try {
            return await track(Promise.resolve(client.sendMessage(payload)));
        } catch {
            throw new Error("消息投递结果未知，请先核对回执。");
        }
    }

    function stop() {
        stopping ??= Promise.resolve().then(async () => {
            authenticated = false;
            stopped.resolve();
            await Promise.allSettled(pending);
            if (!client) return;
            try { await client.disconnect(); } catch { status("disconnectFailed"); }
            try { await client.destroy(); } catch { status("destroyFailed"); }
        });
        return stopping;
    }

    return Object.freeze({ start, send, stop });
}
