# ZStack.Extensions 迁移

[包用法](../../src/ZStack.Extensions/README.md) · [测试](../../tests/ZStack.Extensions.Tests/README.md)

新包仅依赖 .NET 10 / 11 标准库。在需要扩展方法和特性的文件中加入 `using ZStack.Extensions;`，移除原来的 `ZStack.Extensions.Attributes`、`.Models`、`.Utils` 引用。扩展不再注入 `System`、`System.Collections.Generic`、`System.Reflection` 或 `System.IO`。依赖旧版框架的项目需要一起重新编译。

## 先核对差异，再打开回写

旧版 SqlSugar 初始化器曾在种子更新时调用 `entity.Diff(item, true)`。新版 [数据库部署工具](../../tools/ZStack.Database.Deploy/README.md) 按部署清单处理种子，业务对象比较仍可单独使用 `Diff`。应用应分别核对数据库更新列和业务对象的属性标记。

```csharp
using ZStack.Extensions;

var current = new Setting { Code = "live", Enabled = false };
var desired = new Setting { Code = "example", Enabled = true };
var preview = current.Diff(desired);

if (preview.HasChange && preview.Contains(nameof(Setting.Enabled)))
{
    var item = preview.Items.Single();
    Console.WriteLine($"{item.OriginValue} → {item.CurrentValue}");
    current.Diff(desired, updateValue: true);
}

sealed class Setting
{
    public string Code { get; set; } = "";

    [Updateable, ValueMapping(false, "关闭"), ValueMapping(true, "开启")]
    public bool Enabled { get; set; }
}
```

| 核对项 | 新行为与迁移操作 |
|---|---|
| 范围 | 保留按类或按属性选择的 `[Updateable]`。类标记默认选中全部公开可读实例属性。无标记或 `IsIgnore = true` 的类只比较单独选中的属性。属性标记覆盖类默认值。忽略索引器、静态属性和非公开 getter。两个参数必须为同一运行时类型的非空类实例 |
| 相等 | 原 `DataUtils.IsEqual` 可回退到文本比较。新版普通属性使用 `object.Equals`，自定义类型检查其相等实现，集合按需显式标记 `IsJson = true` |
| JSON | 对属性的实际值使用默认 `System.Text.Json` 序列化和 `JsonElement.DeepEquals`。忽略对象键顺序和等值数字的文本差异，保留数组顺序。字符串仍是 JSON 字符串，原始 JSON 文本需事先解析。循环引用或无法序列化的值会中断比较 |
| 映射 | `ValueMapping` 匹配原始显示文本，区分大小写，null 与空串分开。数值采用固定区域格式，日期时间用 `O` 格式。只映射一次，不串联，重复原值会报错。`ValueDiffList.Items` 只读，成员保留 `Property`、`OriginValue`、`CurrentValue` |
| 回写 | 省略 `updateValue` 只生成快照。传 true 会重新比较，先检查所有差异，再写入原始值。只读、私有 setter 和 `init` 属性如有变化会拒绝整次回写，必要时用 `[Updateable(IsIgnore = true)]` 排除。不会深复制引用或回滚已执行的 setter。并发修改同一对象由应用协调 |
| 裁剪 | `Diff` 通过反射读取属性，在 JSON 比较时使用运行时序列化元数据。依赖裁剪或 Native AOT 的调用点应改用静态类型的比较代码和源生成序列化元数据 |

## 时间、解析和格式化

| 旧调用 | 新写法与兼容点 |
|---|---|
| `date.ToTimestampSeconds()` / `ToTimestampMilliseconds()` | 方法名保留。旧实现直接减无时区的纪元，再按浮点数舍入。现按 UTC 时间线向下取整，纪元前 1 tick 得 -1 秒或 -1 毫秒。`DateTimeKind.Local` 使用本机时区，`Unspecified` 要显式传 `sourceTimeZone`。不存在或重复的本地时间须先核对偏移，超出 UTC 范围会报错 |
| `time.ToDateTimeSeconds()` / `ToDateTimeMiMilliseconds()` | 使用 `DateTimeOffset.FromUnixTimeSeconds(time)` / `FromUnixTimeMilliseconds(time)`。如需 UTC 的 `DateTime`，取 `.UtcDateTime`。旧 `.DateTime` 返回 `Unspecified` |
| `text.ParseToDateTime(defaultValue)` | 接受紧凑公历年月日时分秒和[列出的无偏移日期格式](../../src/ZStack.Extensions/README.md#时间和数值)。年或年月补齐为当期首日。小时范围固定为 00 至 23，两个框架均拒绝 24 时。失败返回指定值或 `DateTime.MinValue`。带时区的字符串用 `DateTimeOffset.TryParseExact` |
| `value.ToLongOrDefault()` / `ParseToDouble()` | 接收可空字符串，其他值由调用方显式转换。默认 `CultureInfo.InvariantCulture`，需要本地区域时传 `provider: CultureInfo.CurrentCulture`。分组符、溢出和非有限浮点值返回调用方的默认值，省略时为 0 |
| `size.GetFriendlySize()` | 非负字节数，单位从 B 到 EiB，以 1024 换算，最多两位小数，中点取偶。舍入后若达到 1024 则提升单位，旧的 KB / MB 输出需更新快照 |

时间戳已用于增量同步、游标或持久化记录时，先用已知时间核对存量数值的单位、时区和舍入方式。原值缺少偏移信息时需要业务方提供来源时区，不能按部署机器时区直接解释。

## 集合、字符串和反射

| 旧能力 | 迁移操作 |
|---|---|
| `ForEach` / `ForEachAsync` | 保留从 0 开始的索引。异步遍历按顺序等待，支持 `(item, index, token)` 回调及外部取消令牌，异常或取消时停止并释放枚举器 |
| `ToQueryString` | 接受键值对序列，顺序和重名参数保持不变，空值转空串，空键报错。键值使用 `Uri.EscapeDataString`，空格写为 `%20`。关闭编码会保留原始键值，修复旧版丢失数据的问题。已有签名协议需要按原协议验证编码和参数顺序 |
| `UrlEncode` / `UrlDecode` | URI 组成部分用 `Uri.EscapeDataString` / `Uri.UnescapeDataString`。需保留旧表单里的加号和空格语义时使用 `System.Web.HttpUtility.UrlEncode` / `UrlDecode` |
| `TryToJsonObject` / `TryToJsonArray` / `TryToJsonValue` | 名称保留。无效文本、重复键、空值、JSON null 和节点类型错误均返回 false，输出 null。需要抛异常时直接使用 `JsonNode.Parse` 并检查根节点类型 |
| `ToJson` / `FromJson<T>` | 使用 `JsonSerializer.Serialize` / `Deserialize<T>`。显式传入缩进、名称策略和契约选项，旧版默认缩进与宽松转义需单独核对 |
| `DateTimeConverter` 和时间戳转换器 | 引用 [ZStack.Serialization.Json](Serialization.Json.md)，在每份 `JsonSerializerOptions` 上配置格式或时间戳单位。Web 选装 [ZStack.AspNetCore.Json](../../src/ZStack.AspNetCore.Json/README.md) |
| `IsValidMobile` / `IsValidEmail` / `IsValidIdCard` | 保留字符串扩展，删除重复静态入口。手机号限 11 位 ASCII 数字且以 13 至 19 开头。邮箱限单一裸地址和带点域名。18 位证件号检查字符、出生日期和校验位，兼容 x/X，修复数字校验位与字符比较问题。格式符合不代表身份真实 |
| `HasImplementedRawGeneric` | 开放泛型定义检查类型本身、基类和接口。其他目标按 `Type.IsAssignableFrom` 处理，接收者为 null 时返回 false |
| `GetRealReturnType` / `IsAsync` | 前者解开一层 `Task` 或 `ValueTask`，无结果返回 `typeof(void)`。旧版通过名称前缀推断异步的方法未保留。若只需知道是否返回上述任务类型，可比较 `method.ReturnType != method.GetRealReturnType()` |
| `ToUUID32`、序列 `ToString(separator)`、`IsNullOrEmpty` | 分别用 `guid.ToString("N")`、`string.Join(separator, items)`、`string.IsNullOrEmpty(text)`。其他对象的空值判断直接使用 `is null` |
| 旧版 MD5 和流 SHA-1 摘要 | 不提供同名扩展或自动替换。需要迁移持久化摘要或互操作协议时单独核对格式、用途、编码和读写端版本，不重写存量数据 |
