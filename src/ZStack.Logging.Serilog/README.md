# ZStack.Logging.Serilog

为 .NET 10 和 .NET 11 的 Console、Worker、Web API 提供独立的结构化日志。包只依赖宿主抽象、Serilog 及其宿主、控制台和文件组件。默认以 Information 级别写入控制台。日志事件保留消息模板和具名属性，并携带可用的 Activity TraceId 和 SpanId。

## 通用宿主

示例还需引用 `Microsoft.Extensions.Hosting`。Web API 在 `builder.Build()` 前执行相同的服务注册。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZStack.Logging.Serilog;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddZStackSerilog(builder.Configuration);
using var host = builder.Build();
await host.StartAsync();
var log = host.Services.GetRequiredService<ILogger<Program>>();
using (log.BeginScope(new Dictionary<string, object> { ["BatchId"] = 42 }))
{
    log.LogInformation("导入 {Count} 条订单", 3);
}
await host.StopAsync();
```

通过构造函数注入 `ILogger<T>`，也可注入 `Serilog.ILogger`。每个宿主注册一次，宿主释放时关闭输出。此入口选择 Serilog 作为日志工厂，保留静态 `Log.Logger`，不向原有宿主提供程序重复转发。不要再叠加 `AddSerilog` 或 `UseSerilog`。

不需要宿主的程序可直接创建实例。调用方负责释放。

```csharp
using Microsoft.Extensions.Configuration;
using ZStack.Logging.Serilog;

using var log = new ConfigurationManager().CreateZStackSerilog();
log.Information("批次 {BatchId} 已完成", 42);
```

## 配置

在注册以前完成配置加载。传根配置时读取 `Serilog`，传 `IConfigurationSection` 时按该节读取。默认控制台使用文本。下面的配置按分类设置日志级别，同时写入文本控制台和每天滚动的 JSON 文件。

```json
{
  "Serilog": {
    "MinimumLevel": {
      "Default": "Information",
      "Override": { "Microsoft": "Warning", "Microsoft.Hosting.Lifetime": "Information" }
    },
    "Properties": { "Application": "Orders" },
    "SensitiveProperties": [ "CustomerEmail" ],
    "WriteTo": [
      { "Name": "Console", "Args": { "outputTemplate": "[{Level:u3}][{ShortSourceContext}][{TraceId}] {Message:lj} {ExceptionType}{NewLine}" } },
      { "Name": "File", "Args": { "path": "logs/orders-.jsonl", "rollingInterval": "Day", "formatter": "Json" } }
    ]
  }
}
```

- 这是受支持的 Serilog 配置子集，注册时读取一次，重启后重新加载。未知字段和无效级别会报错。`MinimumLevel` 也可直接填级别名。优先使用 `Default` 和 `Override`，方便环境变量 `Serilog__MinimumLevel__Default` 覆盖。
- `WriteTo` 可用数组或命名对象。未指定时启用一个控制台。显式配置后只启用列出的内置输出。每个宿主最多一个控制台。每个输出可指定 `restrictedToMinimumLevel`，并选择 `formatter` 为 `Json` 或自定义 `outputTemplate`。默认文本保留短分类名，JSON 完整保留结构化字段。
- 文件相对路径按宿主的 `ContentRootPath` 解析，独立实例按 `AppContext.BaseDirectory` 解析。请为不同实例配置独立文件及写入权限。默认不滚动，没有自动清理和大小上限，请部署日志轮转与配额策略。
- `Properties` 用于固定的非敏感属性。默认支持 `ILogger<T>.BeginScope` 字典字段。使用 `Serilog.Context.LogContext` 需显式设置 `"Enrich": ["FromLogContext"]`。该环境上下文随异步执行流传播，多个宿主共享同一个执行流时请优先使用各自的 `BeginScope`。
- 兼容 `Using` 中的 `Serilog.Sinks.Console` 和 `Serilog.Sinks.File`。其他接收器通过代码追加，使用经过脱敏的事件。以 `ZStack.Hangfire.Serilog` 为例，在选定任务存储后调用 `builder.Services.AddZStackHangfireSerilog()`，将上面的通用注册改为以下调用。

```csharp
using ZStack.Hangfire.Serilog;
using ZStack.Logging.Serilog;

builder.Services.AddZStackSerilog(builder.Configuration, (sp, sinks) => sinks.ZStackHangfire(sp));
```

## 数据边界

具名密码、密钥、令牌、票据、连接串、授权头、Cookie、查询串、正文等字段会显示为 `[REDACTED]`。同样处理解构对象、字典、数组及作用域字段。可用 `SensitiveProperties` 增加不区分大小写的敏感字段名。预渲染的 Scope 文本会遮盖。遇到明显的凭据赋值、Bearer 值或带查询参数的 URL 时也会遮盖相应内容。异常仅输出 `ExceptionType`，不传递原始异常、消息和堆栈。

使用固定的消息模板和具名属性。不要将密钥拼进文字、字段名、路径、格式串或对象的 `ToString()`。自由文本、任意序列化字符串和应用自行创建的其他日志管道无法依靠字段规则全面脱敏。为文件和任务控制台设置访问控制。
