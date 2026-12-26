# ZStack.IO

`TempFile` 在 .NET 10 / 11 中创建、读写并清理单个临时文件。包只使用运行库和系统文件接口。

## 创建与读写

```csharp
using ZStack.IO;

await using var file = await TempFile.CreateTextAsync("待处理");
await file.WriteAllTextAsync("完成");
var text = await file.ReadAllTextAsync();

using var binary = TempFile.CreateBytes(new byte[] { 1, 2, 3 });
var bytes = binary.ReadAllBytes();
```

- 用 `Create()` 新建空文件。用 `CreateText`、`CreateLines` 或 `CreateBytes` 新建并写入初始内容。带 `Async` 的方法等待写完再返回，支持 `cancellationToken`。初始化被取消或失败时自动释放本次创建的文件。
- 文本严格按 UTF-8 读写，不添加 BOM。逐行写入接受 `IEnumerable<string?>`，每项末尾写入 `Environment.NewLine`，包括最后一项。空引用按空行处理。
- `ReadAllText` 和 `ReadAllBytes` 每次从头读取全部内容。`WriteAllText` 和 `WriteAllBytes` 覆盖原内容，成功后截断旧尾部。读写均有异步版本。同一实例的操作串行执行。覆盖中途取消或写入失败可能留下部分内容，需要时重新写入。
- 始终使用 `using` 或 `await using`。释放等待当前读写结束，重复释放无效。释放后再次读写会抛出 `ObjectDisposedException`。

## 把路径交给只读工具

`FilePath` 是创建时的绝对路径。优先通过实例读写，它始终使用原始句柄。需要外部读取时，在文件释放前读完并关闭读者，读写时序由调用者协调。

```csharp
using ZStack.IO;

using var file = TempFile.CreateLines(["first", "second"]);
using var input = File.Open(file.FilePath, FileMode.Open, FileAccess.Read,
    FileShare.ReadWrite | FileShare.Delete);
using var reader = new StreamReader(input);
Console.WriteLine(reader.ReadLine());
```

Windows 上创建者保留读写和关闭时删除的权限，外部以只读方式打开时需要上例中的共享标志。普通 `File.OpenRead` 的默认共享方式可能导致共享冲突。

## 目录、平台与清理边界

- `directory` 默认使用系统临时目录，也可以指定已存在的可信本地目录。文件名由运行库随机生成，按 `CreateNew` 创建，重名会失败。实例不会创建或清除父目录，也不会接管已有文件。
- Windows 通过原句柄关闭时删除，阻止其他调用者重新打开写入或改名。仍有外部读者持有句柄时，系统可能延迟最终删除。
- Linux 和 macOS 支持 x64、Arm64，要求系统提供对应的 `fstat` 和 `lstat` 接口。创建权限最多为 `0600`。释放时持有原句柄，核对设备号和 inode，不跟随同名符号链接。路径消失或被替换时保留现状，不查找移走的文件。其他平台或系统接口缺失会在创建前抛出 `PlatformNotSupportedException`。
- Unix 核对身份和删除路径是两个系统操作。选择其他不可信进程无法改名、替换文件的目录，避免同一账号下的程序并发修改路径。身份核对无法防止两步之间的恶意替换。进程异常终止、权限变化或未显式释放可能留下临时文件。
