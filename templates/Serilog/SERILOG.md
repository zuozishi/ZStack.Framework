# 应用日志

通过 `ILogger<T>` 和具名占位符写入结构化日志。默认输出到控制台，起始级别为 Information。调整级别可设置 `Serilog__MinimumLevel__Default=Debug` 和 `Serilog__MinimumLevel__Override__Microsoft=Warning`。使用 `Serilog__MinimumLevel__Override__Microsoft.Hosting.Lifetime=Information` 单独保留启动信息。

## 配置输出

以下示例可以合并到应用 `appsettings.json`。在 Console 项目中请确保该文件复制到输出和发布目录，也可以将配置放入 `Configuration/defaults/logger.json`。设置 `WriteTo` 后仅启用列出的内置输出。

```json
{
  "Serilog": {
    "MinimumLevel": { "Default": "Information" },
    "SensitiveProperties": [ "CustomerEmail" ],
    "WriteTo": [
      { "Name": "Console", "Args": { "formatter": "Json" } }
    ]
  }
}
```

文件输出使用 `File`，`Args` 可指定 `path`、`rollingInterval`、`formatter` 或 `outputTemplate`。相对路径以应用内容根目录为基准。请为写日志的目录配置权限和保留策略。

## 使用边界

- 业务代码通过构造函数获取 `ILogger<T>`。事件包含当前 Activity 的 TraceId 和 SpanId。使用字典型 `BeginScope` 添加批次号等上下文。
- 密码、令牌、连接串等具名字段默认掩码。异常只保留类型。避免拼接凭据、请求正文、完整 URL 或个人信息。在 `SensitiveProperties` 中列出自定义的敏感字段名。
- 如果启用了 `--hangfire-serilog`，任务控制台已接入同一条日志管道。无需再调用 `AddSerilog` 或设置 `Log.Logger`。
