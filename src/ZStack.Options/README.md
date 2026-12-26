# ZStack.Options

为 .NET 10 和 11 的 `IServiceCollection` 绑定默认或命名选项，在宿主启动时校验数据注解。配置来自当前容器的 `IConfiguration`。可以直接使用环境变量、命令行或 appsettings.json，无需安装目录配置包。

```csharp
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ZStack.Options;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddZStackOptions<ReportOptions>()
    .AddZStackOptions<ReportOptions>("Reports:Returns", name: "returns");

using var host = builder.Build();
await host.StartAsync();
try
{
    var orders = host.Services.GetRequiredService<IOptions<ReportOptions>>().Value;
    var returns = host.Services.GetRequiredService<IOptionsMonitor<ReportOptions>>().Get("returns");
    Console.WriteLine($"{orders.Limit} / {returns.Limit}");
}
finally
{
    await host.StopAsync();
}

[OptionsSection("Reports:Orders")]
public sealed class ReportOptions
{
    [Range(1, 100)]
    public int Limit { get; set; } = 10;
}
```

例如通过 `--Reports:Orders:Limit=2 --Reports:Returns:Limit=5` 启动，上面的两个选项分别取得 2 和 5。

## 注册和读取

- 每个类型显式调用 `AddZStackOptions<TOptions>(sectionName, name)`。类型须有公共无参构造函数。节名优先取 `sectionName`，再取 `[OptionsSection]`，最后取去掉末尾 `Options` 的类型名。特性本身不会触发注册。
- 嵌套节用冒号分隔，路径忽略大小写，不能有空段。选项名区分大小写，null 或空字符串表示默认选项。路径各段和选项名都不能带首尾空白或控制字符。
- 在同一个服务集合中，同一类型、名称和节路径只绑定一次。同一类型的同名选项绑定不同节会立即报错。返回原服务集合，可以继续调用 `Configure<TOptions>` 或 `PostConfigure<TOptions>`。
- `IOptions<T>` 提供默认值，`IOptionsSnapshot<T>` 在作用域内缓存，`IOptionsMonitor<T>` 响应配置源发出的重载通知。后两者可通过 `Get(name)` 读取命名选项。

## 校验

缺少配置节时保留模型默认值并继续校验。必填文本可使用 `[Required]`，数值可使用 `[Range]`。嵌套对象或集合元素的校验分别使用 `[ValidateObjectMembers]`、`[ValidateEnumeratedItems]`。支持 `IValidatableObject`。在 .NET 11 上，宿主启动时也运行异步数据注解，运行时读取仍执行同步校验。

配置节应为对象，绑定启用 `ErrorOnUnknownConfiguration`。未知字段、类型转换失败或校验未通过时，启动或首次创建选项会抛出 `OptionsValidationException`。多个选项同时失败时宿主可能聚合异常。仅调用 `Build()` 不会执行启动校验。

错误报告配置节、能确认的模型属性和失败类别。绑定器异常、注解原始消息和配置值不会转发。请使用不含机密的配置节和选项名。应用另行注册的回调和验证器应自行保护错误信息。
