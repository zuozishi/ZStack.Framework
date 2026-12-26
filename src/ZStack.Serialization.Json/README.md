# ZStack.Serialization.Json

在 .NET 10 或 .NET 11 中为一份 `JsonSerializerOptions` 选择时间格式。只依赖 .NET 运行库，支持 `DateTime`、`DateTimeOffset` 及其可空类型。

## 按契约选择时间单位

```csharp
using System.Text.Json;
using ZStack.Serialization.Json;

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    .UseZStackJson(json => json.UnixTimeUnit = UnixTimeUnit.Milliseconds);

var delivery = JsonSerializer.Deserialize<Delivery>(
    """{"scheduledAt":"1250","deliveredAt":null}""", options);
Console.WriteLine(JsonSerializer.Serialize(delivery, options));
// {"scheduledAt":1250,"deliveredAt":null}

public sealed record Delivery(DateTimeOffset ScheduledAt, DateTime? DeliveredAt);
```

`1250` 表示 UTC 纪元后 1.25 秒。若接口约定整秒，选择 `UnixTimeUnit.Seconds`。同一模型有不同单位时，可以只标记相应属性。

```csharp
using System.Text.Json.Serialization;
using ZStack.Serialization.Json;

public sealed class LogEntry
{
    [JsonConverter(typeof(UnixSecondsConverter))]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonConverter(typeof(UnixMillisecondsConverter))]
    public DateTime? UpdatedAt { get; init; }
}
```

- 读取 JSON 整数或只含 ASCII 数字和可选前导负号的字符串。单位由契约指定。写出整数，即使 `NumberHandling` 为其他数值启用了字符串输出。字典键使用相同单位的十进制文本。
- 以 UTC 1970-01-01 零点为原点向下取整。纪元前 1 tick 在两种单位下都写出 `-1`。读取时间戳得到 UTC，原始偏移和低于所选精度的部分不会保留。
- 仅可空类型接受 JSON `null`。无效格式、小数、指数、超范围值和不兼容的 JSON 类型会引发 `JsonException`。

## 使用固定格式

```csharp
using System.Text.Json;
using ZStack.Serialization.Json;

var options = new JsonSerializerOptions()
    .UseZStackJson(json => json.DateTimeFormat = "yyyy-MM-dd HH:mm:ss.fff");

var at = new DateTimeOffset(2024, 3, 1, 2, 3, 4, 567, TimeSpan.FromHours(8));
Console.WriteLine(JsonSerializer.Serialize(at, options));
// "2024-02-29 18:03:04.567"
```

- 按 `CultureInfo.InvariantCulture` 精确读写。格式需包含完整年月日。无偏移格式统一使用 UTC。要保留 `DateTimeOffset` 的偏移和全部小数秒，可选 `O` 或 `yyyy-MM-dd HH:mm:ss.fffffff zzz`。
- 读取 `DateTime` 总是返回 `Kind = Utc`。写入时，`Utc` 直接使用，`Local` 按本机时区转换，`Unspecified` 需要显式设置 `json.UnspecifiedTimeZone`。该设置仅用于写入无时区的值。仅在确认来源为 UTC 时指定 `TimeZoneInfo.Utc`。
- 夏令时跳过或重复的时间、换算后超出 UTC 范围的值会引发 `JsonException`。属性标记独立于全局选项，遇到无时区的 `DateTime` 时请先在业务侧确定时间点。
- 输出只保留格式包含的字段。选择日期格式 `yyyyMMdd` 时读回当天零点。用时间作字典键时，确保格式和单位的精度足以区分各键。

## 与已有选项一起使用

在序列化器首次使用前调用 `UseZStackJson`。返回原选项实例，保留命名规则、编码器和已有转换器的优先级。不选择格式时保留默认行为。相同配置重复应用只追加一次，冲突的二次配置抛出 `InvalidOperationException`。同时设置 `DateTimeFormat` 和 `UnixTimeUnit`、仅设置时区或使用无效格式会在配置阶段抛出 `ArgumentException`。

若多个序列化器共用同一时间约定，可用 `new ZStackJsonOptions { UnixTimeUnit = UnixTimeUnit.Seconds }.CreateConfigurator()` 生成可重复使用的配置委托。生成时即固定设置，后续修改配置对象不会影响已有委托。

ASP.NET Core 可选用 `ZStack.AspNetCore.Json` 同时配置 MVC 和 Minimal API。需要为自定义转换器生成接口文档时，`IZStackJsonTimeConverter` 提供实际的字符串格式或 Unix 单位。
