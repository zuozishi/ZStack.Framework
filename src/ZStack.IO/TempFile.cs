using System.Text;

namespace ZStack.IO;

/// <summary>拥有一个独占新建的临时文件。读写复用原始句柄，释放时仅清理本实例创建的文件。</summary>
public sealed class TempFile : IDisposable, IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly FileStream _stream;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    private TempFile(FileStream stream) => _stream = stream;

    /// <summary>创建时的绝对路径。外部只读访问需允许原句柄的读、写和删除共享。</summary>
    public string FilePath => _stream.Name;

    /// <summary>在已存在的可信目录中新建空文件，默认使用系统临时目录。目录归调用者所有。</summary>
    public static TempFile Create(string? directory = null)
    {
        var root = Path.GetFullPath(directory ?? Path.GetTempPath());
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous,
            BufferSize = 1
        };
        if (OperatingSystem.IsWindows())
        {
            options.Options |= FileOptions.DeleteOnClose;
        }
        else
        {
            UnixFileIdentity.EnsureSupported();
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        // 始终以 CreateNew 打开。碰撞、权限不足或目录缺失时不接管目标，也不尝试清理该路径。
        return new TempFile(new FileStream(Path.Combine(root, Path.GetRandomFileName()), options));
    }

    /// <summary>创建并写入无 BOM 的 UTF-8 文本。</summary>
    public static TempFile CreateText(string content, string? directory = null)
        => CreateBytes(Utf8.GetBytes(content), directory);

    /// <summary>创建并写入无 BOM 的 UTF-8 文本，等待写入完成后返回。</summary>
    public static Task<TempFile> CreateTextAsync(string content, string? directory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        cancellationToken.ThrowIfCancellationRequested();
        return CreateBytesAsync(Utf8.GetBytes(content), directory, cancellationToken);
    }

    /// <summary>创建并逐行写入 UTF-8 文本，每行以系统换行符结束，空引用按空行处理。</summary>
    public static TempFile CreateLines(IEnumerable<string?> lines, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return Initialize(directory, stream =>
        {
            using var writer = new StreamWriter(stream, Utf8, leaveOpen: true);
            foreach (var line in lines)
            {
                writer.WriteLine(line);
            }
        });
    }

    /// <summary>按枚举顺序逐行异步写入，取消或初始化失败时释放文件。</summary>
    public static Task<TempFile> CreateLinesAsync(IEnumerable<string?> lines, string? directory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return InitializeAsync(directory, async (stream, token) =>
        {
            await using var writer = new StreamWriter(stream, Utf8, leaveOpen: true);
            foreach (var line in lines)
            {
                token.ThrowIfCancellationRequested();
                await writer.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
            }
            await writer.FlushAsync(token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>创建文件并在返回前同步写完全部字节。</summary>
    public static TempFile CreateBytes(ReadOnlyMemory<byte> content, string? directory = null)
        => Initialize(directory, stream => stream.Write(content.Span));

    /// <summary>创建文件，等待全部字节写完后返回。调用者应在完成后再复用缓冲区。</summary>
    public static Task<TempFile> CreateBytesAsync(ReadOnlyMemory<byte> content, string? directory = null,
        CancellationToken cancellationToken = default)
        => InitializeAsync(directory, (stream, token) => stream.WriteAsync(content, token), cancellationToken);

    private static TempFile Initialize(string? directory, Action<FileStream> initialize)
    {
        var file = Create(directory);
        try
        {
            initialize(file._stream);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static async Task<TempFile> InitializeAsync(string? directory,
        Func<FileStream, CancellationToken, ValueTask> initialize, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = Create(directory);
        try
        {
            await initialize(file._stream, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return file;
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>从头读取全部内容，按严格 UTF-8 解码。</summary>
    public string ReadAllText() => Utf8.GetString(ReadAllBytes());

    /// <summary>从头异步读取全部内容，按严格 UTF-8 解码。</summary>
    public async Task<string> ReadAllTextAsync(CancellationToken cancellationToken = default)
        => Utf8.GetString(await ReadAllBytesAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>读取原始句柄中的全部字节，每次返回独立副本。</summary>
    public byte[] ReadAllBytes()
    {
        _gate.Wait();
        using var lease = UseStream();
        var bytes = AllocateBuffer();
        _stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>异步读取原始句柄中的全部字节。</summary>
    public async Task<byte[]> ReadAllBytesAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var lease = UseStream();
        var bytes = AllocateBuffer();
        await _stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    /// <summary>用无 BOM 的 UTF-8 文本覆盖文件。</summary>
    public void WriteAllText(string content) => WriteAllBytes(Utf8.GetBytes(content));

    /// <summary>异步覆盖 UTF-8 文本。写入途中发生取消或 I/O 错误时可能只更新部分内容。</summary>
    public Task WriteAllTextAsync(string content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        cancellationToken.ThrowIfCancellationRequested();
        return WriteAllBytesAsync(Utf8.GetBytes(content), cancellationToken);
    }

    /// <summary>覆盖全部字节并截断旧内容。</summary>
    public void WriteAllBytes(ReadOnlySpan<byte> content)
    {
        _gate.Wait();
        using var lease = UseStream();
        _stream.Write(content);
        _stream.SetLength(content.Length);
    }

    /// <summary>异步覆盖全部字节并截断旧内容。写入途中发生取消或 I/O 错误时可能只更新部分内容。</summary>
    public async Task WriteAllBytesAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var lease = UseStream();
        await _stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
        _stream.SetLength(content.Length);
    }

    private byte[] AllocateBuffer()
    {
        var length = _stream.Length;
        return length <= Array.MaxLength ? new byte[length] : throw new IOException("文件超过单个字节数组的容量。");
    }

    private Lease UseStream()
    {
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _stream.Position = 0;
            return new Lease(_gate);
        }
        catch
        {
            _gate.Release();
            throw;
        }
    }

    private readonly struct Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    /// <summary>等待正在执行的读写结束并清理原文件，重复释放无效。</summary>
    public void Dispose()
    {
        _gate.Wait();
        Close();
    }

    /// <summary>异步等待正在执行的读写结束并清理原文件，重复释放无效。</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        Close();
    }

    private void Close()
    {
        using var lease = new Lease(_gate);
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        // 原始流关闭缓冲，所有写入已在持锁期间完成。Unix 不能用按路径删除的 DeleteOnClose。
        using var stream = _stream;
        if (!OperatingSystem.IsWindows() && UnixFileIdentity.Matches(stream.SafeFileHandle, FilePath))
        {
            File.Delete(FilePath);
        }
    }
}
