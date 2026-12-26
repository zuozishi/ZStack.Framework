# 轻推通讯录迁移

[ZStack.QingTui](../../src/ZStack.QingTui/README.md) 的 `QingTuiClient` 同时提供当前和历史成员接口。先确认目标轻应用的[通讯录权限](https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/tong-xun-lu-guan-li/gai-shu/)。查询和变更需要不同权限。订阅号只能按已开放的身份和关注者能力使用。

## 身份和查询范围

| 旧调用 | 新调用 | 范围 |
|---|---|---|
| `GetPagedFollowersAsync` | `GetPagedFollowersAsync` | 返回当前应用的 OpenID 列表和 `HasMore`，页码从 1 开始 |
| `GetOpenIdAsync` | `GetOpenIdAsync` | 按企业成员 ID 查询当前应用的 OpenID |
| `GetMemberDetailByOpenIdAsync` | `GetMemberByOpenIdAsync` | 按当前应用的 OpenID 查询成员，结果使用历史字段格式 |
| `GetPagedMembersAsync` | `GetMembersAsync` 或 `GetLegacyMembersAsync` | 查询企业成员 |
| `GetPagedOrgMembersAsync` | 上述方法传入 `organizationId` | 指定部门。传 `root` 查询第一级，省略则查询全员，空白值会报错 |
| `GetMemberDetailAsync` | `GetMemberAsync` 或 `GetLegacyMemberAsync` | 按企业成员 ID 查详情 |
| `GetDomainIdAsync` | `GetDomainIdAsync` | 按企业号查询企业 ID |
| `GetPagedOrgsAsync`、`GetOrgAsync` | `GetOrganizationsAsync`、`GetOrganizationAsync` | 部门分页和详情。省略 `parentId` 时查询所有部门。`root` 只能表示顶层的父节点，不能用来读取详情 |

手机号查成员 ID 使用 `GetUserIdsByMobileAsync`。该方法按[成员管理](https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/tong-xun-lu-guan-li/cheng-yuan-guan-li/)要求重复传入 `mobileList` 参数。按手机号关联结果，避免假定返回顺序和请求一致。手机号、凭据均可能在请求地址中，日志和追踪不要记录原始 URL。消息收件人使用[当前应用的 OpenID](https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/xiao-xi-tui-song/huo-qu-shi-yong-zhe/)。同一个人在不同应用中可能有不同 OpenID。

## 读取现行成员

以下示例使用已注册的 `QingTuiClient client` 和 `CancellationToken cancellationToken`。`GetMembersAsync` 返回指定页的成员列表。页码从 1 开始，每页取 1 至 1000 人，开启 `needOrganization` 或 `needExtendField` 后每页上限降至 100 人。

```csharp
var members = await client.GetMembersAsync(
    page: 1,
    pageSize: 100,
    needOrganization: true,
    needExtendField: true,
    cancellationToken: cancellationToken);

var topLevel = await client.GetOrganizationsAsync(
    page: 1, pageSize: 100, parentId: "root", cancellationToken: cancellationToken);
```

需要多页时可以调用 `EnumerateMembersAsync`。现行文档没有给出可靠的总数和末页标志。自动读取只在收到空数组时结束，短页后继续请求。`maxPages` 包含用于确认末页的空页。发现重复成员或超出页数预算都会抛出异常。已经消费的部分结果不能当作完整快照。若部署在越界时返回错误而非空数组，请显式读取各页并按该部署约定判断末页。

```csharp
var ids = new List<string>();
await foreach (var member in client.EnumerateMembersAsync(
    maxPages: 20, pageSize: 100, organizationId: "root", cancellationToken: cancellationToken))
{
    ids.Add(member.UserId);
}
```

## 迁移增量同步

[历史成员接口](https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/tong-xun-lu-guan-li/li-shi-ban-ben/)仍列出 `GetLegacyMemberChangesAsync` 对应的 `/team/member/sync`。现行全量查询没有说明如何提供离职事件。依赖离职同步的应用请先验证此历史接口是否可用。仅凭某次读取缺少成员无法区分离职、权限收窄和分页期间的变动。

| 旧调用 | 新调用 | `IsPresent` 为 false 时 |
|---|---|---|
| `GetPagedMembers(syncTime, page, pageSize)` | `GetLegacyMemberChangesAsync` | 成员已退出企业 |
| `GetOrgsBySyncTimeAsync` | `GetOrganizationChangesAsync` | 部门已删除 |

两个接口都接受 `DateTimeOffset`，以 Unix 毫秒发送，包含起点。`QingTuiDirectoryChange<T>` 提供 `Item`、`UpdateTime` 和 `IsPresent`。缺失时间、未知状态或响应缺少列表均会拒绝该页。建议对每个企业、数据范围和同步任务分别保存游标。

1. 每一轮固定起点。成员按 `HasMore` 翻页，部门一次返回变更列表。旧版分页方法每页最多取 100 条。
2. 保留同一毫秒内不同对象的变化，按对象 ID、变更时间和状态处理重复投递。以实际事件时间为准，不能假设结果已经排序。
3. 全部页面持久化成功后再保存本轮最大变更时间，下一轮从该值开始。空轮次保留原起点。失败时按上次已提交游标重读。

## 显式选择写入协议

| 场景 | 调用与提交方式 |
|---|---|
| 现行成员 | `CreateMemberAsync`、`UpdateMemberAsync`、`DeleteMemberAsync` 分别用 POST、PUT、DELETE 提交 JSON。创建传国家代码、手机号和资料。创建和更新均需姓名 |
| 历史成员 | `CreateLegacyMemberAsync`、`UpdateLegacyMemberAsync`、`DeleteLegacyMemberAsync` 均用 POST 表单。创建方法另接收初始密码，须从机密源获取 |
| [部门维护](https://www.qingtui.com/devdoc/docs/fu-wu-duan-api/tong-xun-lu-guan-li/bu-men-guan-li/) | `CreateOrganizationAsync`、`UpdateOrganizationAsync`、`DeleteOrganizationAsync` 使用表单。排序值非负，`autoSequence` 可调整冲突的排序。平台拒绝删除仍含成员或子部门的部门 |

- 现行更新参数表使用 `userId`，示例使用 `accountId`。调用 `UpdateMemberAsync` 时用 `QingTuiMemberIdField.UserId` 或 `AccountId` 指定已确认的字段。创建按参数表发送 `countryCode`，删除按示例将 `userId` 放进请求体。
- 现行资料 `QingTuiMemberProfile` 用 `OrganizationList` 表示多部门任职，用 `ExtendFieldList` 表示自定义字段。`QingTuiMembership.Sequence` 按文档拼写 `sequnce` 发出。未赋值的可选字段省略，显式传入的空数组会发送。请预先核实空数组是否会清除现有归属。
- 历史写入必须选择 `QingTuiLegacyMemberProtocol.Documented` 或 `OriginalSdk`。前者使用带 `/single` 的历史文档路径和 `org_list[n]`。后者按旧客户端路径创建、删除，使用单部门 `org_id`。旧路径没有出现在当前公开文档中，须在对应环境确认后才选用。两个协议都通过 `/team/member/update/single` 更新。
- 客户端不会自动改用另一套字段、路径或写入协议。超时或回执不明时先对照目标目录。回退前暂停新写入、保留原有游标、复核已更改的成员和部门，再恢复旧写入方。

## 验证

[测试](../../tests/ZStack.QingTui.Tests/Directory/)使用本地模拟 HTTP 响应，覆盖路径、编码、分页、缺失结果、时区、成员退出及协议选择。测试不连接企业平台。切换前在目标部署核对授权、响应字段、实际终止页和增量事件，再按授权范围单独验证写入。

```powershell
dotnet test tests/ZStack.QingTui.Tests -c Release --filter FullyQualifiedName~DirectoryTests
```
