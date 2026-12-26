# __PROJECT_NAME__

项目使用 `__FRAMEWORK__`。首次还原需在 NuGet 源中提供项目文件指定的运行库和测试依赖。

```sh
dotnet restore
dotnet test -c Release --no-restore
dotnet run --project src --no-restore -- --urls http://127.0.0.1:5080
dotnet publish src -c Release --no-restore
```

| GET | 预期 |
|---|---|
| `/api/health` | 200，返回 `{"status":"ok"}` |
| `/api/orders/1` | 200，返回订单 |
| `/api/orders/0` | 400，校验失败，错误码为 `validation_failed` |
| `/api/orders/2` | 404，订单不存在 |

测试使用本机动态端口。模拟身份、受保护端点和异常探针均只在测试宿主中启用。实际应用需自行选择认证和授权方案。
