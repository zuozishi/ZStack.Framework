# 轻推消息迁移与联调

从 [ZStack.QingTui](../../src/ZStack.QingTui/README.md) 取得当前应用的 `QingTuiClient`。下例的 `client` 已选定应用，`ct` 是调用方的取消令牌。发送会产生实际业务操作，先在本地用 [模拟 HTTP 测试](../../tests/ZStack.QingTui.Tests/Messaging/) 核对请求。只有获得授权后才向指定测试接收人发送。

## 指定收件范围

旧版无收件人重载会向所有关注者发送。迁移时逐处确认意图。新接口的第一项参数必须显式给出收件范围。名单不能为空、重复或含空白标识。普通消息的名单上限为 50 人，SDK 不会自动拆分或扩大范围。

| 目标 | 调用 | [发送接口][send]对应路径 |
|---|---|---|
| 当前应用的一个 OpenID | `QingTuiRecipient.Single(openId)` | `single` |
| 指定 OpenID 名单 | `QingTuiRecipient.Many(openIds)` | `mass` |
| 所有关注者 | `QingTuiRecipient.AllFollowers()` | `service` |
| 一个群聊 | `QingTuiRecipient.Channel(channelId)` | `channel` |

- `SendTextMessageAsync`、`SendImageMessageAsync`、`SendFileMessageAsync`、`SendNewsMessageAsync`、`SendCardMessageAsync` 支持上表四种目标。
- `SendTextCardMessageAsync`、`SendKeyValueMessageAsync` 排除所有关注者。键值消息一至六行，副标题和页脚采用官方示例的 `text` 键，值颜色使用 `valueColor`。
- 消息类型和应用权限仍需核对。[消息概述][overview]对订阅号的文本卡片、键值和通用卡片等能力有限制。各消息采用请求示例的 `to_user`、`to_users` 数组和 `channel_id`。
- 接口成功返回消息 ID。历史 `SendRichMessageAsync` 对应 `SendLegacyRichMessageAsync`，需用 `JsonElement` 传入旧富文本对象，仅接受名单或全部关注者。该方法保留旧路径，现行说明未列出同一路径。请先核对目标版本，不会为普通消息自动切换到历史协议。

```csharp
var user = QingTuiRecipient.Single(openId);
var messageId = await client.SendTextMessageAsync(user, "工单已受理", ct);
var cardId = await client.SendTextCardMessageAsync(user,
    new QingTuiTextCard("工单进度", "https://app.example.org/tickets/1",
        [new QingTuiText("已受理", QingTuiTextColor.Highlight)], "查看"), ct);
```

### 上传及复用媒体

`UploadMediaAsync` 读取流的当前位置至结尾，保留调用方对流的所有权。图片支持 JPG、JPEG、PNG，检查扩展名及文件头。按[媒体上传接口][media]标注的 300K 和 30M 分别采用 300 KiB、30 MiB 上限。文件名不得包含路径。为避免超限时发出半个请求，SDK 在内存中检查内容。对于不可定位流，最多读取上限外一个字节。上传并发量较高时，应用应限制同时打开的流数。

```csharp
var mediaId = await client.UploadMediaAsync(QingTuiMediaType.Image, imageStream, "cover.png", ct);
await client.SendNewsMessageAsync(user,
    [new QingTuiNewsArticle("检修提醒", "https://app.example.org/notice/1", "请查看通知", mediaId)], ct);
```

### 交互卡片

按[通用卡片说明][card]组合分割线、区块和操作组。`QingTuiCardElement` 提供文本、图片、日期、输入、下拉菜单、链接、提交和图标链接组。表单字段键和按钮值由应用约定，业务服务负责再次验证操作者和数据。只发送卡片不会自动注册处理操作的端点。

```csharp
var card = QingTuiCard.Create(
    QingTuiCardBlock.Section("检修确认"),
    QingTuiCardBlock.Divider(),
    QingTuiCardBlock.Section("备注", QingTuiCardElement.Input("note", 2)),
    QingTuiCardBlock.Actions(
        QingTuiCardElement.Submit("confirm", "确认", "yes", wholeCard: true),
        QingTuiCardElement.Link("detail", "查看工单", "https://app.example.org/tickets/1")));
await client.SendCardMessageAsync(user, card, ct);
```

已有卡片可调用 `QingTuiCard.FromJson(json)`，传入带有 `content.blocks` 的卡片对象文本。该入口只校验基本结构。不要事先将其转义为 JSON 字符串，客户端会在 `message.content` 中完成这一步。

## 待办与完成

[发送消息参考][send]和[待办专题][process]描述了两种不同协议。按部署和已有请求记录显式选择，授权联调时请用最小范围验证，不会在失败后换地址、换协议或自动重发。

| 协议 | 地址和认证 | 名单上限 | 批量结果 |
|---|---|---:|---|
| `QingTuiProcessProtocol.V1` | 主地址，查询参数 `access_token` | 50 | `data` |
| `QingTuiProcessProtocol.Bearer` | 备用地址，Bearer 请求头，处理链接要求 HTTPS | 100 | `data.send_result` |

```csharp
var protocol = QingTuiProcessProtocol.V1;
var recipients = QingTuiRecipient.Many(openIds);
var receipts = await client.SendProcessMessageAsync(recipients,
    new QingTuiProcessMessage("审批", "请核对工单", "https://app.example.org/approval/1"),
    protocol, ct);
```

返回结果按原名单排序。`Accepted` 表示收到了该用户的消息 ID，`Failed` 表示 Bearer 协议明确返回了该用户但没有消息 ID，`Unknown` 表示该人回执缺失或 V1 未提供有效 ID。重复、陌生收件人或格式不符会导致异常。将应用、协议、业务单号、OpenID 和消息 ID 一起持久化。网络中断、超时或响应不明确时先对账，避免重发。待办仅支持单人和指定名单。

业务确认完成后，取出已保存的回执，调用 `await client.MarkProcessCompleteAsync(messageId, openId, protocol, ct)`。完成操作不可依靠客户端回滚撤销。

## 流式文本

[流式消息][stream]使用备用地址与 Bearer 认证。`deltas` 是 `IAsyncEnumerable<string>`，每项提供新增文本。请传递来源消息 ID 和数字账号 ID。

```csharp
var result = await client.SendTextStreamAsync(QingTuiRecipient.Channel(channelId),
    launchMessageId, launchAccountId, deltas, ct);
```

- 仅支持单人和群聊。首段就绪后才请求一次性占位。单一 HTTP/1.1 分块请求逐行发送 NDJSON，增量使用状态 1，正常结束使用状态 2 和完整内容。自定义 HTTP 客户端应设置能覆盖生成过程的超时。
- 每段 1 至 2000 个字符，总长至多 10000 个字符。客户端按单人每秒 10 次、群聊每秒 5 次控制单个流的发送间隔。多个流并行时由应用协调同一收件人和应用总配额。占位后 30 秒内需发出首段，整体窗口为 5 分钟。生成器应响应取消令牌。
- 生成出错或后续片段超限时，若连接可写则发送状态 5 并向调用方报告失败。取消或断线不重放占位符。正常返回的两个 ID 可供后续对账，不能用来重新发送同一流。
- 离线测试核对请求体、逐行输出、响应及取消。上线前仍需在目标部署确认代理不缓存请求体、分块传输可用、限额和终端显示符合预期。

[send]: https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/xiao-xi-tui-song/fa-song-xiao-xi/
[overview]: https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/xiao-xi-tui-song/gai-shu/
[media]: https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/xiao-xi-tui-song/shang-chuan-duo-mei-ti-wen-jian/
[card]: https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/xiao-xi-tui-song/ka-pian-xiao-xi-jie-gou/
[process]: https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/xiao-xi-tui-song/dai-ban-xiao-xi-fa-song-zhi-nan/
[stream]: https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/xiao-xi-tui-song/liu-shi-xiao-xi-fa-song-zhi-nan/
