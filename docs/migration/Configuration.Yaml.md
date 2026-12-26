# 迁移 YAML 目录配置

[目录扩展](../../src/ZStack.Configuration.Yaml/README.md) · [报表示例](../../samples/ReportDemo/Program.cs) · [选项绑定](Options.md)

应用需要保留 `.yaml` 或 `.yml` 时引用 `ZStack.Configuration.Yaml`。该包同时引入 `ZStack.Configuration`。只用 JSON、INI 的应用可以继续使用基础包，依赖中没有 YamlDotNet。

## 调整入口和目录

```csharp
using ZStack.Configuration.Yaml;

builder.AddZStackDirectoryDefaultsWithYaml();
```

在创建宿主构建器之后、读取业务配置之前调用。已有 `AddZStackDirectoryDefaults()` 的项目直接替换该调用。旧项目若通过 `ConfigurationDirectory` 指定目录，可将对应路径显式传给 `AddZStackDirectoryDefaultsWithYaml("settings")`。

| 旧版路径或行为 | 迁移方式 |
|---|---|
| `Configuration/orders.yaml` | 将公共值放到 `Configuration/defaults/orders.yaml` |
| `Configuration/orders.Development.yml` | 将差异放到 `Configuration/environments/Development/orders.yml` |
| 通过文件名推断环境 | 目录由宿主环境名决定。文件名中的点没有特殊含义 |
| 同一批文件重复定义同一键 | 同层只保留一份定义。环境差异放到对应环境目录 |
| 依赖配置文件自动重载 | 此入口提供启动快照，变更后重启应用 |

`defaults` 目录必需。两层都只读取顶层文件，跳过 `*.schema.json`。所有文件解析和冲突检查通过后，目录值才会加入宿主。确认构建和发布会复制实际文件，参考[示例项目](../../samples/ReportDemo/ReportDemo.csproj)。启动进程的 `ContentRootPath` 应指向包含配置目录的路径。

## 迁移前核对

1. 将 YAML 改为单个根映射。把含冒号的扁平键拆成嵌套映射，用明确的值替代标签、锚点、别名和合并键。相同映射中的键不能仅大小写不同。映射和序列合计最多 64 层。
2. 将需要保留的文字 `null`、`~` 或空字符串加引号。未加引号的 `null`、`Null`、`NULL`、`~` 及省略值都是显式 null。数字、日期和布尔值按标量文本交给绑定器。
3. 按完整路径逐键检查合并结果。环境层的 `[9]` 覆盖基础层的 `[1, 2]` 后结果为 `[9, 2]`，空集合和 null 也不会删除低优先级的子键。需要整体替换的数组只保留一个来源。
4. 对照宿主已加载的 appsettings、环境变量、命令行和程序内赋值，这些来源均优先于目录，显式 null 也会保留。路径和键名会出现在错误诊断中，凭据请交给机密配置源。

## 验证与回退

```powershell
dotnet test tests/ZStack.Configuration.Yaml.Tests -c Release
dotnet run --project samples/ReportDemo -f net10.0 -c Release -- --environment=Development
dotnet run --project samples/ReportDemo -f net11.0 -c Release -- --environment=Development --Reports:Orders:Limit=1
```

报表的 `Limit` 基础值为 2，开发环境覆盖为 3，命令行再次覆盖为 1。核对两次输出分别包含 `rows=3` 和 `rows=1`。回退到基础包时先把 YAML 内容转换为 JSON 或 INI 并核对完整键，确保生效目录中仅保留支持的格式，再恢复 `AddZStackDirectoryDefaults()` 和基础包引用。
