import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import { setImmediate as tick } from "node:timers/promises";
import test from "node:test";
import { createAssistant } from "./assistant.mjs";

const event = Object.freeze({
    type: "event_callback", app_id: "orders", domain_id: "demo", event_id: "message-1",
    event: { type: "app_mention", text: "hello" }
});

function build(overrides, failConnect = false) {
    const state = { statuses: [], received: [], acks: [], sent: [], calls: [] };
    class FakeClient extends EventEmitter {
        constructor(options) {
            super();
            state.client = this;
            state.options = options;
        }
        async connect() {
            state.calls.push("connect");
            if (failConnect) throw new Error("fake-secret");
            this.emit("connected");
            this.emit("authenticated", { accessToken: "fake-secret" });
        }
        async sendAck(id, result) {
            state.acks.push([id, result]);
            if (state.failAck) throw new Error("fake-secret");
        }
        async sendMessage(data) {
            state.sent.push(data);
            if (state.failSend) throw new Error("fake-secret");
            return { id: "accepted" };
        }
        disconnect() {
            state.calls.push("disconnect");
            this.emit("disconnected");
        }
        destroy() {
            state.calls.push("destroy");
            this.removeAllListeners();
        }
    }
    state.bot = createAssistant(FakeClient, {
        appid: "orders", appsecret: "fake-secret", domainId: "demo",
        serverUrl: "https://test.invalid",
        onMessage: message => state.received.push(message),
        onStatus: status => state.statuses.push(status),
        ...overrides
    });
    return state;
}

test("constructor stays offline, start subscribes once, stop disconnects and destroys", async () => {
    const fixture = build({ maxReconnectAttempts: 0, reconnectInterval: 2000 });
    const { bot, calls, statuses } = fixture;
    assert.equal(fixture.client, undefined);
    await assert.rejects(bot.send("text", { sendType: "service" }, {}));
    await Promise.all([bot.start(), bot.start()]);
    assert.deepEqual(calls, ["connect"]);
    assert.equal(fixture.options.autoAck, false);
    assert.equal(fixture.options.debug, false);
    assert.equal(fixture.options.maxReconnectAttempts, 0);
    assert.equal(fixture.options.reconnectInterval, 2000);
    assert.equal(fixture.options.openUrl, "https://test.invalid");
    fixture.client.emit("tokenUpdate", { access_token: "fake-secret" });
    fixture.client.emit("error", new Error("fake-secret"));
    fixture.client.emit("heartbeatTimeout");
    fixture.client.emit("disconnected");
    await assert.rejects(bot.send("text", { sendType: "service" }, {}));
    fixture.client.emit("reconnected");
    fixture.client.emit("authenticated");
    assert.deepEqual(statuses, ["connected", "authenticated", "tokenUpdate", "error", "heartbeatTimeout",
        "disconnected", "reconnected", "authenticated"]);
    await Promise.all([bot.stop(), bot.stop()]);
    assert.deepEqual(calls, ["connect", "disconnect", "destroy"]);
    assert.equal(fixture.client.listenerCount("message"), 0);
    await assert.rejects(bot.start());
});

test("acknowledge only after a shared successful delivery and drain on stop", async () => {
    const gate = Promise.withResolvers();
    let calls = 0;
    const fixture = build({ onMessage: () => { calls++; return gate.promise; } });
    await fixture.bot.start();
    fixture.client.emit("message", event);
    fixture.client.emit("message", event);
    const stopped = fixture.bot.stop();
    fixture.client.emit("message", { ...event, event_id: "late" });
    await tick();
    assert.equal(calls, 1);
    assert.deepEqual(fixture.acks, []);
    assert.deepEqual(fixture.calls, ["connect"]);
    gate.resolve();
    await stopped;
    assert.deepEqual(fixture.acks, [["message-1", true], ["message-1", true]]);
});

test("stop interrupts an unresponsive handshake without leaking the connection", async () => {
    const started = Promise.withResolvers();
    let destroyed = false;
    class ConnectingClient extends EventEmitter {
        connect() {
            started.resolve();
            return new Promise(() => {});
        }
        disconnect() {}
        destroy() { destroyed = true; }
    }
    const bot = createAssistant(ConnectingClient, {
        appid: "orders", appsecret: "fake-secret", domainId: "demo",
        serverUrl: "https://test.invalid", onMessage() {}
    });
    const connecting = assert.rejects(bot.start(), /失败/);
    await started.promise;
    await bot.stop();
    await connecting;
    assert.equal(destroyed, true);
});

test("reject untrusted identities and handler failures without leaking secrets", async () => {
    const fixture = build({ onMessage: async () => { throw new Error("fake-secret"); } });
    await fixture.bot.start();
    fixture.client.emit("message", event);
    fixture.client.emit("message", { ...event, domain_id: "foreign" });
    fixture.client.emit("message", { ...event, app_id: "foreign" });
    fixture.client.emit("message", { ...event, event_id: "" });
    await tick();
    assert.equal(fixture.acks.length, 3);
    assert.ok(fixture.acks.every(([, ok]) => ok === false));
    assert.ok(fixture.statuses.includes("invalidMessage"));
    fixture.failAck = true;
    fixture.client.emit("message", event);
    await fixture.bot.stop();
    assert.ok(fixture.statuses.includes("ackFailed"));
    assert.ok(!JSON.stringify(fixture.statuses).includes("fake-secret"));
});

test("only event_callback requires ACK", async () => {
    const fixture = build({ eventType: "action" });
    await fixture.bot.start();
    const action = { type: "action", app_id: "orders", domain_id: "demo" };
    fixture.client.emit("message", action);
    await fixture.bot.stop();
    assert.deepEqual(fixture.received, [action]);
    assert.deepEqual(fixture.acks, []);
});

test("preserve explicit targets and avoid automatic retry on ambiguous failure", async () => {
    const fixture = build();
    const { bot, sent } = fixture;
    await bot.start();
    const body = { content: "test" };
    for (const [sendType, recipient, key] of [
        ["single", "open", "to_user"], ["mass", ["a", "b"], "to_users"], ["channel", "group", "channel_id"]
    ]) {
        assert.deepEqual(await bot.send("text", { sendType, recipient }, body), { id: "accepted" });
        assert.deepEqual(sent.at(-1), { type: "text", sendType, message: { [key]: recipient, message: body } });
    }
    await bot.send("text", { sendType: "service" }, body);
    assert.deepEqual(sent.at(-1).message, { message: body });
    fixture.failSend = true;
    await assert.rejects(bot.send("text", { sendType: "single", recipient: "open" }, body), /未知/);
    assert.equal(sent.length, 5);
    await bot.stop();
});

test("invalid targets never become broadcasts", async () => {
    const { bot, sent } = build();
    await bot.start();
    for (const recipient of [[], [" "], Array(3), ["open", "open"], Array.from({ length: 51 }, (_, i) => String(i))]) {
        await assert.rejects(bot.send("text", { sendType: "mass", recipient }, {}), TypeError);
    }
    await assert.rejects(bot.send("todo", { sendType: "channel", recipient: "target" }, {}), TypeError);
    await assert.rejects(bot.send("keyValue", { sendType: "service" }, {}), TypeError);
    await assert.rejects(bot.send("file", { sendType: "service", recipient: [] }, {}), TypeError);
    assert.deepEqual(sent, []);
    await bot.stop();
});

test("require secure endpoints and release resources after connection failure", async () => {
    for (const serverUrl of ["http://remote.invalid", "https://u:p@remote.invalid", "https://remote.invalid/?s=secret", ""]) {
        assert.throws(() => build({ serverUrl }), TypeError);
    }
    assert.throws(() => build({ appsecret: "" }), TypeError);
    assert.throws(() => build({ maxReconnectAttempts: -1 }), TypeError);
    const { bot, calls } = build({}, true);
    await assert.rejects(bot.start(), { message: "轻推消息代理连接失败。" });
    assert.deepEqual(calls, ["connect", "disconnect", "destroy"]);
});
