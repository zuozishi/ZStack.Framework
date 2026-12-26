# 配置轻推

模板通过 `--qingtui` 引用 `ZStack.QingTui`。未提供 `QingTuiClient` 配置节时跳过注册，应用仍可离线运行。提供该节后，启动时会调用 `AddZStackQingTui` 校验配置。注册和获取客户端均不会访问轻推或发送消息。

通过部署环境或机密配置源提供以下两个值。不要把密钥写入源码、命令行或日志。

| 配置键 | 环境变量 | 用途 |
|---|---|---|
| `QingTuiClient:Clients:0:AppId` | `QingTuiClient__Clients__0__AppId` | 应用标识 |
| `QingTuiClient:Clients:0:Secret` | `QingTuiClient__Clients__0__Secret` | 应用密钥 |

多个应用按 `0`、`1`、`2` 依次配置，每个应用使用独立的 AppId。私有部署可设置 `QingTuiClient__Host` 指定开放平台 HTTPS 地址。更新配置后重启应用。

配置完成后，可在业务服务中注入 `ZStack.QingTui.IQingTuiClientService`，调用 `clients.Get(appId)` 取得已注册的客户端。在应用自行授权的业务操作中调用相应 API。
