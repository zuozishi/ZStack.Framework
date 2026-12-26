# ZStack.Extensions.Tests

在仓库根目录运行两个目标框架的离线测试。

```powershell
dotnet test tests/ZStack.Extensions.Tests/ZStack.Extensions.Tests.csproj -c Release
```

- `ObjectDiffTests` 检查标记、映射、快照、JSON 结构比较、显式回写、提交前检查和独立实例并发。
- `ConversionTests` 使用合成时区和自定义数字格式，覆盖纪元前取整、夏令时、日期上下界、24 时、非有限值和文件大小升位。
- `EnumerableTests` 覆盖查询串编码、顺序等待、异常、取消和枚举器释放。
- `StringTests` 检查 JSON 错误、重复键和输入格式，证件号用合成区域码。
- `ReflectionTests` 验证泛型查找和异步结果解包。

用例无需连接外部服务，也不依赖实际个人资料。
