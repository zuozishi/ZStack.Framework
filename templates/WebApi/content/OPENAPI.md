# __PROJECT_NAME__ 接口文档

从项目根目录启动本机开发服务。

```sh
dotnet run --project src -- --environment Development --urls http://127.0.0.1:5080
```

打开 [OpenAPI JSON](http://127.0.0.1:5080/openapi/default.json) 查看订单和健康检查。使用 `--scalar` 生成的项目还可以在 [Scalar](http://127.0.0.1:5080/scalar/) 中试调 `GET /api/orders/1`。仅指定 `--openapi` 时不包含界面依赖。

默认仅在 Development 映射文档。`OpenApi__Enable=false` 关闭所有文档。已安装 Scalar 时，`OpenApi__EnableScalar=false` 单独关闭界面。

如需独立的订单文档，在 `OrdersController` 标注 `[ApiExplorerSettings(GroupName = "orders")]`，并在启动参数追加 `--OpenApi:Groups:orders 订单`。此时订单出现在 `/openapi/orders.json`，健康检查仍在默认分组。

若要在其他环境开放文档，先为应用配置身份验证并注册读取策略，设置 `OpenApi:AuthorizationPolicy` 为策略名，再将对应环境加入 `OpenApi:Environments`。文档授权与订单接口的访问控制分别配置。
