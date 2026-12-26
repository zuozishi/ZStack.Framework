using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ZStack.IO;

internal static class UnixFileIdentity
{
    private static readonly bool MacIntel =
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    private static readonly bool Supported = HasStatFunctions();

    internal static void EnsureSupported()
    {
        if (!Supported)
        {
            throw new PlatformNotSupportedException("本平台无法核对临时文件的设备号和 inode。");
        }
    }

    private static bool HasStatFunctions()
    {
        // 旧版 libc 可能只有带版本的 stat 入口。在创建任何文件之前确认可用。
        if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) ||
            RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64) ||
            !NativeLibrary.TryLoad("libc", typeof(UnixFileIdentity).Assembly, null, out var library))
        {
            return false;
        }
        try
        {
            return NativeLibrary.TryGetExport(library, MacIntel ? "fstat$INODE64" : "fstat", out _) &&
                   NativeLibrary.TryGetExport(library, MacIntel ? "lstat$INODE64" : "lstat", out _);
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    internal static bool Matches(SafeFileHandle handle, string path)
    {
        // 句柄一直打开，原 inode 无法被重用。lstat 不跟随同名符号链接。
        var result = MacIntel ? MacFStat(handle, out var original) : FStat(handle, out original);
        if (result != 0)
        {
            throw IdentityError(Marshal.GetLastPInvokeError());
        }
        result = MacIntel ? MacLStat(path, out var current) : LStat(path, out current);
        if (result != 0)
        {
            const int NoSuchFile = 2;
            var error = Marshal.GetLastPInvokeError();
            if (error == NoSuchFile)
            {
                return false;
            }
            throw IdentityError(error);
        }

        return original.Device == current.Device && original.Inode == current.Inode;
    }

    private static IOException IdentityError(int error) =>
        new("无法确认临时文件的身份，已保留原路径。", new Win32Exception(error));

    // 限定上述 64 位 ABI。为完整 stat 结构保留空间，仅使用前 16 字节。
    // Darwin 的 st_dev 为 32 位，后面还有 mode 和 nlink，inode 同样位于偏移 8。
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] private ulong _linuxDevice;
        [FieldOffset(0)] private uint _macDevice;
        [FieldOffset(8)] internal ulong Inode;

        internal readonly ulong Device => OperatingSystem.IsMacOS() ? _macDevice : _linuxDevice;
    }

    [DllImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static extern int FStat(SafeFileHandle handle, out Stat stat);

    [DllImport("libc", EntryPoint = "lstat", SetLastError = true)]
    private static extern int LStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out Stat stat);

    [DllImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static extern int MacFStat(SafeFileHandle handle, out Stat stat);

    [DllImport("libc", EntryPoint = "lstat$INODE64", SetLastError = true)]
    private static extern int MacLStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out Stat stat);
}
