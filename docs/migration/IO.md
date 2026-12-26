# ZStack.IO 迁移

[包用法与平台约束](../../src/ZStack.IO/README.md) · [测试](../../tests/ZStack.IO.Tests/README.md)

引用 `ZStack.IO`，把 `using ZStack.Core.IO;` 改为 `using ZStack.IO;`。新包适用于 .NET 10 / 11，不需要 Web 宿主。将旧构造函数改为下列工厂。

| 旧写法 | 同步创建 | 异步创建 |
|---|---|---|
| `new TempFile()` | `TempFile.Create()` | 空文件没有初始化写入，可直接使用 `Create()` |
| `new TempFile(text)` | `TempFile.CreateText(text)` | `await TempFile.CreateTextAsync(text, cancellationToken: token)` |
| `new TempFile(lines)` | `TempFile.CreateLines(lines)` | `await TempFile.CreateLinesAsync(lines, cancellationToken: token)` |
| `new TempFile(bytes)` | `TempFile.CreateBytes(bytes)` | `await TempFile.CreateBytesAsync(bytes, cancellationToken: token)` |

旧版字节构造函数启动异步写入后直接返回，立即读文件或释放可能与写入冲突。新版两种创建方式都等初始化完成再交付实例。异步创建完成后才能复用输入缓冲区。创建取消或失败会触发清理。

```csharp
using ZStack.IO;

static async Task<byte[]> PrepareAsync(byte[] bytes, string directory, CancellationToken token)
{
    await using var file = await TempFile.CreateBytesAsync(bytes, directory, token);
    return await file.ReadAllBytesAsync(token);
}
```

## 调整路径访问和释放方式

1. 将按路径调用的 `File.ReadAllText`、`File.ReadAllBytes`、`File.WriteAllText`、`File.WriteAllBytes` 改为同名实例方法，异步方法传入取消令牌。文本使用严格 UTF-8，读入时不会自动识别或移除 BOM。覆盖操作中途失败不回滚，业务需要重试时请完整重写。
2. `FilePath` 仍可传给允许共享的只读工具。Windows 外部只读句柄需指定 `FileShare.ReadWrite | FileShare.Delete`，详情见[路径读取示例](../../src/ZStack.IO/README.md#把路径交给只读工具)。修改文件请通过实例完成。需要独占路径或自行替换文件的工具要另行管理自己的工作文件。
3. 使用 `using` 或 `await using`，等待所有读写任务完成。实例只持有新建文件的句柄，不扫描目录。重复释放不会清理后来复用该路径的其他文件。

## 部署检查

Windows 使用句柄关闭时删除。Linux / macOS 的 x64、Arm64 进程需提供对应的 `fstat`、`lstat`。其他平台或接口不可用时，创建前报 `PlatformNotSupportedException`。部署前分别检查系统临时目录或自定义 `directory` 的读、写和删除权限。自定义目录需提前建好。

Unix 释放时核对原句柄和路径的设备号、inode。已被移走的文件由移动方负责，替换文件与同名符号链接原样保留。核对与删除之间存在时间窗口，无法抵御同一用户在这两步之间并发替换路径。使用可信本地目录，避免共享给能改名或替换文件的不可信任务。
