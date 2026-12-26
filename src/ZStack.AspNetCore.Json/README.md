# ZStack.AspNetCore.Json

为同一宿主下的 Minimal API 和 MVC 统一设置 JSON 时间格式。适用 .NET 10 和 11。依赖 `ZStack.Serialization.Json` 和 ASP.NET Core 共享框架。

```csharp
using ZStack.AspNetCore.Json;
using ZStack.Serialization.Json;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddZStackJson(json => json.UnixTimeUnit = UnixTimeUnit.Milliseconds);
builder.Services.AddControllers();

var app = builder.Build();
app.MapPost("/deliveries", (Delivery delivery) => delivery);
app.MapControllers();
app.Run();

public sealed record Delivery(DateTimeOffset ScheduledAt, DateTime? DeliveredAt);
```

请求 `{"scheduledAt":"1250","deliveredAt":null}` 得到 `{"scheduledAt":1250,"deliveredAt":null}`。时间点为 UTC 1970-01-01 00:00:01.250。无法解析或超出范围的值会触发 JSON 读取错误。使用默认请求绑定和 `[ApiController]` 时返回 HTTP 400。

要输出固定格式的 UTC 字符串，请将上面唯一的注册改为以下设置。

```csharp
builder.Services.AddZStackJson(json =>
{
    json.DateTimeFormat = "yyyy-MM-dd HH:mm:ss.fff";
    json.UnspecifiedTimeZone = TimeZoneInfo.Utc;
});
```

仅在已确认无时区的 `DateTime` 值表示 UTC 时使用这里的 `UnspecifiedTimeZone`。建议在对外模型中使用 `DateTimeOffset`。

## 边界

- 注册时运行一次配置委托并校验。每个宿主调用一次，重复注册会报错。应用仍自行注册控制器、路由与错误处理。
- 时间转换器在常规配置后追加。两套选项保留各自的命名策略、缩进和已有转换器。属性级的 `[JsonConverter(typeof(UnixSecondsConverter))]` 可单独选择秒。
- 影响使用默认 JSON 选项的请求与响应。路由、查询参数、请求头、手工传给 `Results.Json` 的选项和其他序列化器均独立。Console、缓存或消息契约可在自己的 `JsonSerializerOptions` 上调用 `UseZStackJson`。
- 自定义转换器会影响 OpenAPI 对时间的推断。如果项目使用 OpenAPI，参考仓库中 `samples/JsonDemo/TimeSchemaTransformer.cs` 和 `Program.cs` 通过 `ConfigureAll<OpenApiOptions>` 显式映射文档类型和单位。本包不引入 OpenAPI。
- 移除 `AddZStackJson` 可恢复平台选项。上线或回退前，检查调用方是否使用相同单位，必要时切换到新版本端点。
