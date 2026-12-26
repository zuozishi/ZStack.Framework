# JSON 时间转换迁移

[独立包](../../src/ZStack.Serialization.Json/README.md) · [Web 集成](../../src/ZStack.AspNetCore.Json/README.md) · [测试](../../tests/ZStack.Serialization.Json.Tests/README.md)

移除旧版 `using ZStack.Core.Serialization;`，引用 `ZStack.Serialization.Json` 并导入同名命名空间。旧模型上的属性标注可以逐个替换。整个接口统一格式时，可在该接口使用的 `JsonSerializerOptions` 上集中配置。

| 旧调用 | 新写法 |
|---|---|
| `new DateTimeConverter("yyyy-MM-dd HH:mm:ss")` | `options.UseZStackJson(json => json.DateTimeFormat = "yyyy-MM-dd HH:mm:ss")` |
| `new TimeStampSecondsConverter()` | `options.UseZStackJson(json => json.UnixTimeUnit = UnixTimeUnit.Seconds)` |
| `new TimeStampMillisecondsConverter()` | `options.UseZStackJson(json => json.UnixTimeUnit = UnixTimeUnit.Milliseconds)` |
| `[JsonConverter(typeof(TimeStampSecondsConverter))]` | `[JsonConverter(typeof(UnixSecondsConverter))]` |
| `[JsonConverter(typeof(TimeStampMillisecondsConverter))]` | `[JsonConverter(typeof(UnixMillisecondsConverter))]` |
| 旧版 `ToJson` 和 `FromJson<T>` | 调用 `JsonSerializer.Serialize` 和 `JsonSerializer.Deserialize<T>`，显式传入选项。核对缩进、名称策略与转义要求 |

## 先确认历史值表示的时间点

旧版时间戳转换器直接用 `DateTime` 减去无时区纪元，再将浮点数舍入成整数。读取时得到 `Kind = Unspecified`。新版按 UTC 时间线向下取整，读取 `DateTime` 得到 `Utc`，读取 `DateTimeOffset` 得到零偏移。

| 业务时间点 | Unix 秒 | Unix 毫秒 |
|---|---:|---:|
| `1970-01-01T08:00:00+08:00` | 0 | 0 |
| `1970-01-01T00:00:01.750Z` | 1 | 1750 |
| `1969-12-31T23:59:59.9999999Z` | -1 | -1 |

原系统若把东八区的 `1970-01-01 08:00:00` 直接减去无时区纪元，会写出 `28800` 秒。把这个旧值当成标准 Unix 秒读取会晚八小时。请用已知业务记录核对来源时区、单位和舍入方式。`UnspecifiedTimeZone` 只在将无时区的 `DateTime` 写入 JSON 时生效，无法修复已有数字。

```csharp
using System.Text.Json;
using ZStack.Serialization.Json;

// 已核实这批数据的无时区值使用固定东八区。
var source = TimeZoneInfo.CreateCustomTimeZone("UTC+08", TimeSpan.FromHours(8), "UTC+08", "UTC+08");
var options = new JsonSerializerOptions().UseZStackJson(json =>
{
    json.UnixTimeUnit = UnixTimeUnit.Seconds;
    json.UnspecifiedTimeZone = source;
});
var oldValue = new DateTime(1970, 1, 1, 8, 0, 0, DateTimeKind.Unspecified);
Console.WriteLine(JsonSerializer.Serialize(oldValue, options)); // 0
```

- `DateTimeKind.Utc` 使用 UTC，`Local` 使用本机时区。`Unspecified` 默认拒绝写入。属性级转换器独立于选项，请先把无时区值转换为确认过的 `DateTimeOffset` 或 UTC 时间。
- 遇到夏令时缺失或重复的时间，先按业务记录核实偏移。超出范围或无法确定唯一时间点时，写入抛出 `JsonException`。
- 旧版 `DateTimeConverter` 通过当前区域性宽松解析字符串。新版要求按固定区域格式精确匹配，包含完整年月日。无偏移格式按 UTC 读写。需要保留原始偏移和小数秒时，用 `DateTimeOffset` 配合 `O` 或 `yyyy-MM-dd HH:mm:ss.fffffff zzz`。
- 旧版时间戳转换器可能将无效输入读成 `DateTime.MinValue`。新版只接受整数和带可选前导负号的十进制数字字符串，拒绝小数、指数和超范围值。无效输入引发 `JsonException`。只有可空类型接受 JSON `null`。

## 切换和回退

1. 区分请求、响应、消息和缓存的时间契约。先用历史样本验证负值、空值、跨日换算与精度。若同一模型混用单位，给相应属性单独标记转换器。
2. 每份 `JsonSerializerOptions` 在首次使用前选择一种格式。已有自定义转换器优先。默认无配置时使用平台行为。对持久化数据或缓存键使用版本化契约，避免两版消费者把同一个数字解释成不同单位。
3. Web 项目可引用 `ZStack.AspNetCore.Json`，在同一宿主调用一次 `services.AddZStackJson(...)`。参考 [JsonDemo](../../samples/JsonDemo/Program.cs) 和[文档转换器](../../samples/JsonDemo/TimeSchemaTransformer.cs)核对 MVC、Minimal API 和 OpenAPI 的时间类型与单位。
4. 保留旧版读取路径直至调用方切换完成。回退时恢复旧端点或旧版序列化配置，同时恢复对应的缓存前缀和消息契约。移除 `UseZStackJson` 或 `AddZStackJson` 会恢复宿主原有设置，模型上的属性标记仍生效。
