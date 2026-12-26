# ZStackConsoleApp

项目使用 `__FRAMEWORK__`。首次还原需在 NuGet 源中提供项目文件指定的 ZStack.Configuration 和 Microsoft.Extensions.Hosting。

```sh
dotnet restore
dotnet run --no-restore
dotnet run --no-restore -- --Import:BatchSize=250
dotnet publish -c Release --no-restore
```

`Configuration/defaults/import.json` 的默认批量大小为 100。命令行与环境变量 `Import__BatchSize` 可以覆盖该值。合法范围为 1 到 1000，启动校验失败时返回退出码 1。发布后可从任意工作目录运行。
