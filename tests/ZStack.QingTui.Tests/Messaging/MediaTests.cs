namespace ZStack.QingTui.Tests.Messaging;

public sealed class MediaTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Response = """{"type":"file","media_id":"media-1","created_at":"0123456789123"}""";

    private sealed class NonSeekableStream(int size) : Stream
    {
        public int BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int bytes = Math.Min(buffer.Length, size - BytesRead);
            buffer.Span[..bytes].Fill((byte)'x');
            if (BytesRead == 0 && bytes >= 3)
            {
                buffer.Span[0] = 0xff;
                buffer.Span[1] = 0xd8;
                buffer.Span[2] = 0xff;
            }
            BytesRead += bytes;
            return ValueTask.FromResult(bytes);
        }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task UploadsOnlyRemainingBytesAndDoesNotCloseStream()
    {
        using var server = new MessageServer(Response);
        using var source = new MemoryStream("omit:sample-data"u8.ToArray()) { Position = 5 };
        var id = await server.Client.UploadMediaAsync(QingTuiMediaType.File, source, "a.txt", Token);
        Assert.Equal("media-1", id);
        Assert.True(source.CanRead);
        var sent = Assert.Single(server.Sent);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("/v1/media/upload", sent.Uri.AbsolutePath);
        Assert.Contains("type=file", sent.Uri.Query);
        Assert.Contains("access_token=opaque", sent.Uri.Query);
        Assert.Equal("multipart/form-data", sent.MediaType);
        Assert.Contains("name=media", sent.Body);
        Assert.Contains("filename=a.txt", sent.Body);
        Assert.Contains("sample-data", sent.Body);
        Assert.DoesNotContain("omit:", sent.Body);
    }

    [Fact]
    public async Task AcceptsImageAtLimitOnNonSeekableStream()
    {
        using var server = new MessageServer("""{"media_id":"picture"}""");
        using var source = new NonSeekableStream(300 * 1024);
        var id = await server.Client.UploadMediaAsync(QingTuiMediaType.Image, source, "a.JpEg", Token);
        Assert.Equal("picture", id);
        var sent = Assert.Single(server.Sent);
        Assert.Contains("type=image", sent.Uri.Query);
        Assert.Contains("image/jpeg", sent.Body);
        Assert.Equal(300 * 1024, source.BytesRead);
    }

    [Theory]
    [InlineData(QingTuiMediaType.Image, 300 * 1024)]
    [InlineData(QingTuiMediaType.File, 30 * 1024 * 1024)]
    public async Task RejectsOversizeReadBeforeSigningOrUploading(QingTuiMediaType type, int maxSize)
    {
        using var server = new MessageServer();
        using var source = new NonSeekableStream(maxSize + 8192);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            server.Client.UploadMediaAsync(type, source, "file.jpg", Token));
        Assert.Equal(maxSize + 1, source.BytesRead);
        Assert.Equal(0, server.Calls);
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("a.png")]
    [InlineData(@"folder\a.jpg")]
    [InlineData("../a.jpg")]
    [InlineData("a.jpg\r\nHeader-Injection: bad")]
    public async Task RejectsInvalidNamesAndMismatchedImageTypes(string name)
    {
        using var server = new MessageServer();
        using var source = new NonSeekableStream(64);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            server.Client.UploadMediaAsync(QingTuiMediaType.Image, source, name, Token));
        Assert.Equal(0, server.Calls);
    }

    [Fact]
    public async Task RejectsEmptyOrCancelledStream()
    {
        using var server = new MessageServer();
        using var source = new NonSeekableStream(0);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            server.Client.UploadMediaAsync(QingTuiMediaType.File, source, "file.bin", Token));
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            server.Client.UploadMediaAsync(QingTuiMediaType.File, source, "file.bin", cancelled.Token));
        Assert.Equal(0, server.Calls);
    }
}
