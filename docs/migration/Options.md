# 迁移选项绑定与校验

[ZStack.Options](../../src/ZStack.Options/README.md) · [报表示例](../../samples/ReportDemo/Program.cs) · [YAML 目录配置](Configuration.Yaml.md)

旧版 `ZStack.Core` 的选项扩展和 `ZStack.Core.Attributes.OptionsSectionAttribute` 迁入独立包。引用 `ZStack.Options` 并导入同名命名空间。每个宿主只注册自己需要的选项类型。启用目录默认值时，先选择目录入口，再调用业务注册。

```csharp
using ZStack.Options;

builder.Services.AddZStackOptions<OrderReportOptions>("Reports:Orders");
```

保留旧调用 `AddZStackOptions<OrderReportOptions>()` 时，模型可标记 `[OptionsSection("Reports:Orders")]`。显式节路径优先于特性，两者均省略时从类型名去掉末尾的 `Options`，例如 `OrderReportOptions` 使用 `OrderReport`。类型没有该后缀时使用完整的简单类型名。仅添加特性不会注册类型，也不会扫描程序集。

## 读取和命名

| 旧用法或场景 | 迁移方式 |
|---|---|
| `App.GetOptions<T>()` 或静态服务定位器 | 由当前宿主注入 `IOptions<T>`，读取 `Value` |
| 同一模型对应多个配置节 | 分别传入节路径和选项名，例如 `AddZStackOptions<OrderReportOptions>("Reports:Archive", name: "archive")` |
| 每个作用域读取一次最新设置 | 注入 `IOptionsSnapshot<T>`，命名选项调用 `Get("archive")` |
| 长驻服务响应配置重载 | 注入 `IOptionsMonitor<T>`。配置源须发出变更通知，目录默认值只在启动时加载 |
| 在绑定后修正默认值 | 沿用 `Configure<T>` 或 `PostConfigure<T>`。命名选项使用带名称的重载 |

选项名区分大小写，null 和空字符串对应同一个默认名称。节路径忽略大小写，不能指向根或包含空段。每个服务集合按类型和选项名识别注册。重复绑定同一节不会重复追加集合或验证器，改绑其他节会抛出 `InvalidOperationException`。迁移时核对原有的 `BindConfiguration` 和 `Configure<T>(section)`，避免为同一名称保留两套绑定。

## 处理失败与默认值

- 缺少整个配置节时，模型初始值和 `Configure`、`PostConfigure` 仍然生效。必须显式提供的字段不要预填通过验证的默认值。使用 `[Required]` 检查可空值，数值范围使用 `[Range]`。如需强制存在整个节，在业务注册前调用宿主的 `GetRequiredSection`。
- 旧版原生绑定可能忽略未知字段。新入口设置 `ErrorOnUnknownConfiguration = true`，请先将遗留字段或拼写错误从生效配置中移出。检查部署环境变量、命令行参数和目录值共同形成的最终配置。
- 选项应为带公共无参构造函数的类。使用 `[ValidateObjectMembers]` 或 `[ValidateEnumeratedItems]` 检查嵌套成员。启动时验证所有已注册名称。在 .NET 11 中异步注解可参与启动校验，运行时仍需同步实现。
- 一次性任务也要执行 `await host.StartAsync()`。单项失败通常抛出 `OptionsValidationException`，多项失败时检查聚合异常。捕获错误后停止业务执行，避免在日志中打印配置对象。
- 包会保留节名、可识别的模型属性和失败类别，隐藏底层异常、配置原值和自定义注解消息。使用非敏感名称。另行注册的 `Configure`、`Validate` 和 `IValidateOptions<T>` 由应用自行控制诊断内容。

## 验证与回退

```powershell
dotnet test tests/ZStack.Options.Tests -c Release
dotnet run --project samples/ReportDemo -f net10.0 -c Release -- --Reports:Orders:Limit=0
```

第二条命令应在报表生成前退出，返回码为 2，输出包含 `invalid Reports:Orders`。将 `0` 改为 `1` 后应生成一行。回退到原生 `AddOptions<T>(name)` 时，逐个名称显式恢复节绑定、校验和 `ValidateOnStart()`。再次核对未知字段处理和日志脱敏行为。
