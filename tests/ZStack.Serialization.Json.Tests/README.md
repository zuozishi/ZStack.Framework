# ZStack.Serialization.Json.Tests

在仓库根目录运行 .NET 10 和 .NET 11 的 xUnit v3 离线测试。

```powershell
dotnet test tests/ZStack.Serialization.Json.Tests/ZStack.Serialization.Json.Tests.csproj -c Release
```

用例通过 `System.Text.Json` 实际读写 JSON。

- `UnixTimeTests` 验证负数取整、两种单位的上下界、整数和数字字符串、无效输入、可空字段、属性级单位和字典键。
- `DateTimeFormatTests` 验证固定区域格式、闰日、跨日换算、非整小时偏移、精度和非法格式。
- `TimeZoneTests` 使用合成时区覆盖夏令时缺失与重复时间，并验证本地、UTC、未指定时区和换算越界。
- `JsonOptionsTests` 验证已有设置和转换器优先级、配置快照、并发隔离、重复配置与类型元数据。
