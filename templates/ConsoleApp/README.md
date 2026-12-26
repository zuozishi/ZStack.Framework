# ZStack Console

安装该模板包后运行 `dotnet new zstack-console -n ImportJob -f net10.0`。支持 `net10.0` 和 `net11.0`，默认选择 `net10.0`。

还原源需包含对应版本的 `ZStack.Configuration` 和 Microsoft.Extensions.Hosting。进入生成目录后运行 `dotnet run -- --Import:BatchSize=250`。默认批量大小为 100，允许范围为 1 到 1000。应用在启动时校验配置，校验失败返回退出码 1。
