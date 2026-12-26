# ZStack.Extensions

适用于 .NET 10 和 .NET 11。项目引用此包后添加 `using ZStack.Extensions;` 即可使用。包仅依赖 .NET 运行库，无需注册服务。

## 比较两个对象

```csharp
using ZStack.Extensions;

var before = new Profile { Id = 7, Status = 0, Tags = ["a"] };
var after = new Profile { Id = 9, Status = 1, Tags = ["a"] };

var preview = before.Diff(after);
var change = preview.Items.Single();
Console.WriteLine($"{change.Property.Name} {change.OriginValue} → {change.CurrentValue}");
// Status 停用 → 启用

before.Diff(after, updateValue: true);
// before.Id 仍为 7，before.Status 变为 1

[Updateable]
sealed class Profile
{
    [Updateable(IsIgnore = true)]
    public int Id { get; set; }

    [ValueMapping(0, "停用"), ValueMapping(1, "启用")]
    public int Status { get; set; }

    [Updateable(IsJson = true)]
    public string[] Tags { get; set; } = [];
}
```

- 只比较运行时类型相同的类实例。未标记的类仅比较带 `[Updateable]` 的属性。类上标记后，默认比较有公开 getter 的实例属性，跳过索引器。属性上的标记覆盖类默认值。用 `IsIgnore = true` 排除主键和敏感字段。
- 普通属性按 `object.Equals` 比较。`IsJson = true` 使用 `System.Text.Json` 默认设置序列化属性值并按 JSON 结构比较。对象键顺序不影响结果，数组顺序影响结果。需要比较 JSON 文本的内容时，先将文本解析为 `JsonElement`。
- `HasChange` 和 `Contains(nameof(Profile.Status))` 可快速判断变更。`Items` 是按属性名排序的只读显示快照。`ValueMapping` 按固定区域格式的显示文本匹配一次，允许映射 null，重复原值会抛出异常。显示值可能含业务数据，写日志前应按应用要求脱敏。
- 传入 `updateValue: true` 后，会先比较并检查所有变化项，再按顺序调用公开 setter。只读、非公开 setter 和 `init` 变化项使本次回写失败。回写复制原始属性值，引用类型共享同一实例。业务 setter 抛出异常时先前写入不会回滚。调用方需独占被修改的对象。
- `Diff` 依赖反射和运行时 JSON 元数据。裁剪和 Native AOT 应用请使用显式字段比较与源生成的 JSON 契约。

## 时间和数值

```csharp
using ZStack.Extensions;

var date = "20240229083000".ParseToDateTime();
long milliseconds = date.ToTimestampMilliseconds(TimeZoneInfo.Utc);
DateTimeOffset instant = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
long seconds = instant.UtcDateTime.ToTimestampSeconds();

long quantity = "7".ToLongOrDefault(defaultValue: -1);
double price = "12.5".ParseToDouble(defaultValue: -1);
string size = 1536L.GetFriendlySize(); // 1.5 KiB
```

- `ParseToDateTime` 支持 `yyyy` 至 `yyyyMMddHHmmss` 每两位递增的紧凑格式，支持 `yyyy-M-d`、`yyyy/M/d` 加可选的 `HH:mm` 或 `HH:mm:ss`，也接受无偏移的 `yyyy-MM-ddTHH:mm:ss` 和最多七位小数秒。小时为 00 至 23。成功结果的 `Kind` 为 `Unspecified`，失败返回 `defaultValue` 或 `DateTime.MinValue`。
- Unix 秒或毫秒按时间线向下取整。`Utc` 和 `Local` 使用自身时区，`Unspecified` 必须指定 `sourceTimeZone`。夏令时跳过或重复的本地时刻会抛出异常。已有偏移的时间直接使用 `DateTimeOffset`。
- 数值使用固定区域格式，可传 `provider`。解析失败、溢出或非有限浮点值返回指定值，默认 0。分组符不参与解析。非负文件大小按 1024 进制显示，保留至多两位小数，中点舍入到偶数。

## 集合、文本和反射

```csharp
using ZStack.Extensions;

var query = new Dictionary<string, string> { ["q"] = "a b" }.ToQueryString();
// q=a%20b
if ("[1,2]".TryToJsonArray(out var data))
{
    await data.ForEachAsync(async (item, index, cancellationToken) =>
    {
        await Console.Out.WriteLineAsync($"{index} {item}".AsMemory(), cancellationToken);
    });
}
```

- `ForEach` 和 `ForEachAsync` 按输入顺序提供从 0 开始的索引。异步遍历逐项等待，异常或取消会终止遍历。将调用方的令牌传给 `ForEachAsync` 即可传递到三参数回调。
- `ToQueryString` 接受键值对序列，保留顺序和重名键，空值写为空串，拒绝空键。默认按 `Uri.EscapeDataString` 转义，结果不带问号。仅当数据已经编码时才考虑传 `urlEncode: false`。
- `TryToJsonObject`、`TryToJsonArray`、`TryToJsonValue` 对无效输入、重复键、JSON null 或根节点类型不符返回 false。`IsValidMobile`、`IsValidEmail`、`IsValidIdCard` 只检查格式，不能证明身份或可达性。
- `HasImplementedRawGeneric` 查找类型本身、基类和接口匹配的泛型定义。`GetRealReturnType` 解开一层 `Task` 或 `ValueTask`，无结果时返回 `typeof(void)`。
