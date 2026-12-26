# 配置轻推

模板通过 `--qingtui` 引用 `ZStack.QingTui`。未提供 `QingTuiClient` 配置节时跳过注册，应用仍可离线运行。提供该节后，启动时会调用 `AddZStackQingTui` 校验配置。注册和获取客户端均不会访问轻推或发送消息。

通过部署环境或机密配置源提供以下两个值。不要把密钥写入源码、命令行或日志。

| 配置键 | 环境变量 | 用途 |
|---|---|---|
| `QingTuiClient:Clients:0:AppId` | `QingTuiClient__Clients__0__AppId` | 应用标识 |
| `QingTuiClient:Clients:0:Secret` | `QingTuiClient__Clients__0__Secret` | 应用密钥 |

多个应用按 `0`、`1`、`2` 依次配置，每个应用使用独立的 AppId。私有部署可设置 `QingTuiClient__Host` 指定开放平台 HTTPS 地址。更新配置后重启应用。

## 凭据缓存

- 只选择 `--qingtui` 时，令牌和 JS 票据保存在当前宿主。组合 `--cache memory` 时自动复用内存缓存，`qt:*` 存放按宿主加密的凭据快照。
- 组合 `--cache redis` 时，按 `CACHE.md` 配置连接及前缀。启用轻推客户端还需用 `QingTuiCache__Key` 注入独立的 32 字节随机密钥的 Base64 编码。同组实例使用相同的密钥、数据库和前缀，缺少密钥时启动失败。
- Redis 普通业务键与轻推共享凭据使用独立的键空间。请勿同时使用进程内和共享存储签发同一应用的令牌。切换后端、前缀或密钥时先停用旧签发方。

配置完成后，可在业务服务中注入 `ZStack.QingTui.IQingTuiClientService`，调用 `clients.Get(appId)` 取得已注册的客户端。在应用自行授权的业务操作中调用相应 API。
