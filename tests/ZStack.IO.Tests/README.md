# ZStack.IO.Tests

在仓库根目录运行双目标测试。

```powershell
dotnet test tests/ZStack.IO.Tests/ZStack.IO.Tests.csproj -c Release
```

每个用例独占测试目录。覆盖字节写完再返回、严格 UTF-8、逐行写入、覆盖截断、初始化失败与取消、并发读写和重复释放。Windows 验证共享读取及拒绝外部写入和改名。Linux / macOS 验证访问权限、移走文件、同名替换与符号链接，测试不会扫描或清理已有业务目录。
