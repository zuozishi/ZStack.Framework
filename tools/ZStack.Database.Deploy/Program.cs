using System.Runtime.InteropServices;
using ZStack.Database.Deploy;

// Windows 在 MAX_PATH 附近可能无法解析 SQLite 的无扩展名导入。
// 仅从工具自身的 RID 目录加载，显式使用完整文件名和扩展长度路径。
if (OperatingSystem.IsWindows())
{
    var rid = "win-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
    var path = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", "e_sqlite3.dll");
    if (path.Length >= 248 && File.Exists(path))
    {
        var absolute = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
            : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        var sqlite = new Lazy<IntPtr>(() => NativeLibrary.Load(absolute));
        NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly,
            (name, _, _) => name == "e_sqlite3" ? sqlite.Value : IntPtr.Zero);
    }
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    stop.Cancel();
};
return Cli.Run(args, Console.Out, Console.Error, stop.Token);
