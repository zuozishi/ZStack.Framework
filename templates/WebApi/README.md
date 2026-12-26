# ZStack Web API

安装该模板包后运行 `dotnet new zstack-webapi -n Orders.Api -f net10.0`。支持 `net10.0` 和 `net11.0`，默认选择 `net10.0`。

默认应用只引用 `ZStack.AspNetCore`。添加 `--directory-config` 可启用 `ZStack.Configuration` 并生成订单配置。还原源需包含对应版本的运行库及测试依赖。

进入生成目录，运行 `dotnet test` 后执行 `dotnet run --project src -- --urls http://127.0.0.1:5080`。可访问 `/api/health` 和 `/api/orders/1`。测试使用本机动态端口，无需外部服务。
