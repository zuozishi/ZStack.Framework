using System.Text;

namespace ZStack.IO.Tests;

public sealed class TempFileTests
{
    [Fact]
    public void OwnsOnlyTheGeneratedFileAndAllowsSharedRead()
    {
        using var directory = new TestDirectory();
        directory.Write("keep", "existing");
        var existing = Path.Combine(directory.Path, "keep");
        string path;
        using (var file = TempFile.Create(directory.Path))
        {
            path = file.FilePath;
            Assert.Equal(directory.Path, Path.GetDirectoryName(path));
            Assert.True(File.Exists(path));
            Assert.Empty(file.ReadAllBytes());
            file.WriteAllText("报告🌱");
            using var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var data = new byte[reader.Length];
            reader.ReadExactly(data);
            Assert.Equal(Encoding.UTF8.GetBytes("报告🌱"), data);
            if (OperatingSystem.IsWindows())
            {
                Assert.Throws<IOException>(() =>
                    File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
                Assert.Throws<IOException>(() => File.Move(path, Path.Combine(directory.Path, "moved")));
            }
            else
            {
                var allowed = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                Assert.Equal((UnixFileMode)0, File.GetUnixFileMode(path) & ~allowed);
            }
        }
        Assert.False(File.Exists(path));
        Assert.Equal("existing", File.ReadAllText(existing));
        Assert.Equal(existing, Assert.Single(Directory.EnumerateFiles(directory.Path)));
    }

    [Fact]
    public void RejectsInvalidOrMissingDirectoriesWithoutCreatingThem()
    {
        using var directory = new TestDirectory();
        var missing = Path.Combine(directory.Path, "missing");
        Assert.Throws<DirectoryNotFoundException>(() => TempFile.Create(missing));
        Assert.Throws<ArgumentException>(() => TempFile.Create(""));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    [Fact]
    public async Task TextAndLinesHaveTheSameSyncAndAsyncEncoding()
    {
        using var directory = new TestDirectory();
        var token = TestContext.Current.CancellationToken;
        const string content = "α\r\n乙\0🚀";
        using var first = TempFile.CreateText(content, directory.Path);
        await using var second = await TempFile.CreateTextAsync(content, directory.Path, token);
        Assert.NotEqual(first.FilePath, second.FilePath);
        Assert.Equal(content, first.ReadAllText());
        Assert.Equal(content, await second.ReadAllTextAsync(token));
        Assert.Equal(Encoding.UTF8.GetBytes(content), await first.ReadAllBytesAsync(token));
        Assert.Equal(first.ReadAllBytes(), second.ReadAllBytes());

        string?[] lines = ["first", null, "", "最后一行"];
        using var third = TempFile.CreateLines(lines, directory.Path);
        await using var fourth = await TempFile.CreateLinesAsync(lines, directory.Path, token);
        Assert.Equal(string.Join(Environment.NewLine, lines) + Environment.NewLine, third.ReadAllText());
        Assert.Equal(third.ReadAllBytes(), await fourth.ReadAllBytesAsync(token));
        using var empty = TempFile.CreateLines([], directory.Path);
        Assert.Empty(empty.ReadAllBytes());
    }

    [Fact]
    public async Task ByteCreationCompletesBeforeReturnAndOverwritesTruncate()
    {
        using var directory = new TestDirectory();
        var token = TestContext.Current.CancellationToken;
        var original = new byte[1024 * 1024 + 17];
        new Random(7).NextBytes(original);
        var input = original.ToArray();
        using var first = TempFile.CreateBytes(input, directory.Path);
        await using var second = await TempFile.CreateBytesAsync(input, directory.Path, token);
        Array.Clear(input);
        Assert.Equal(original, first.ReadAllBytes());
        Assert.Equal(original, await second.ReadAllBytesAsync(token));
        first.WriteAllBytes([1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, await first.ReadAllBytesAsync(token));
        await first.WriteAllTextAsync("x", token);
        Assert.Equal("x", first.ReadAllText());
        await first.WriteAllBytesAsync(ReadOnlyMemory<byte>.Empty, token);
        Assert.Empty(first.ReadAllText());
    }

    [Fact]
    public void InvalidUtf8AndUnpairedSurrogatesAreReported()
    {
        using var directory = new TestDirectory();
        using var file = TempFile.CreateBytes(new byte[] { 0xff }, directory.Path);
        Assert.Throws<DecoderFallbackException>(file.ReadAllText);
        Assert.Throws<EncoderFallbackException>(() => file.WriteAllText("\ud800"));
        Assert.Equal(new byte[] { 0xff }, file.ReadAllBytes());
    }

    [Fact]
    public async Task FailedInitializationDisposesEnumeratorAndCleansOnlyItsOwnFile()
    {
        using var directory = new TestDirectory();
        directory.Write("keep", "existing");
        var error = new InvalidOperationException();
        var disposed = 0;
        IEnumerable<string> Fail()
        {
            try
            {
                yield return new string('a', 16384);
                throw error;
            }
            finally
            {
                disposed++;
            }
        }

        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => TempFile.CreateLines(Fail(), directory.Path)));
        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TempFile.CreateLinesAsync(Fail(), directory.Path, TestContext.Current.CancellationToken)));
        Assert.Equal(2, disposed);
        Assert.Equal("existing", File.ReadAllText(Assert.Single(Directory.EnumerateFiles(directory.Path))));
    }

    [Fact]
    public async Task CancellationDuringInitializationCleansUpAndPreCancellationSkipsEnumeration()
    {
        using var directory = new TestDirectory();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var calls = 0;
        IEnumerable<string> Cancel()
        {
            calls++;
            yield return new string('a', 16384);
            source.Cancel();
            yield return "stop";
        }

        for (var i = 0; i < 2; i++)
        {
            var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                TempFile.CreateLinesAsync(Cancel(), directory.Path, source.Token));
            Assert.Equal(source.Token, cancelled.CancellationToken);
        }
        Assert.Equal(1, calls);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TempFile.CreateBytesAsync(new byte[1], directory.Path, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TempFile.CreateTextAsync("stop", directory.Path, source.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    [Fact]
    public async Task CancelledAccessLeavesTheInstanceUsable()
    {
        using var directory = new TestDirectory();
        await using var file = TempFile.CreateText("original", directory.Path);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => file.ReadAllTextAsync(source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => file.WriteAllTextAsync("new", source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => file.WriteAllBytesAsync(new byte[32], source.Token));
        Assert.Equal("original", file.ReadAllText());
        await file.WriteAllTextAsync("ok", TestContext.Current.CancellationToken);
        Assert.Equal("ok", file.ReadAllText());
    }

    [Fact]
    public async Task ConcurrentWritesAndReadsNeverSharePositionOrExposePartialUpdates()
    {
        using var directory = new TestDirectory();
        var a = new string('A', 32768);
        var b = new string('B', 65536);
        await using var file = TempFile.CreateText(a, directory.Path);
        var token = TestContext.Current.CancellationToken;
        await Task.WhenAll(Enumerable.Range(0, 40).Select(async index =>
        {
            await Task.Yield();
            if (index % 3 == 0)
            {
                await file.WriteAllTextAsync(b, token);
            }
            else if (index % 3 == 1)
            {
                file.WriteAllText(a);
            }
            else
            {
                var snapshot = await file.ReadAllTextAsync(token);
                Assert.True(snapshot == a || snapshot == b);
            }
        }));
    }

    [Fact]
    public async Task RepeatedDisposalWaitsForReadAndNeverReclaimsReusedPath()
    {
        using var directory = new TestDirectory();
        var token = TestContext.Current.CancellationToken;
        var content = new string('x', 1024 * 1024);
        var file = TempFile.CreateText(content, directory.Path);
        var path = file.FilePath;
        var read = file.ReadAllTextAsync(token);
        await Task.WhenAll(file.DisposeAsync().AsTask(), Task.Run(file.Dispose, token), file.DisposeAsync().AsTask());
        Assert.Equal(content, await read);
        Assert.False(File.Exists(path));

        File.WriteAllText(path, "replacement");
        file.Dispose();
        await file.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(file.ReadAllBytes);
        Assert.Throws<ObjectDisposedException>(() => file.WriteAllText("bad"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => file.ReadAllTextAsync(token));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => file.WriteAllTextAsync("bad", token));
        Assert.Equal("replacement", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("file")]
    [InlineData("link")]
    public void ExternalRenameCannotRedirectReadsWritesOrCleanup(string replacement)
    {
        using var directory = new TestDirectory();
        using var file = TempFile.CreateText("original", directory.Path);
        var path = file.FilePath;
        var other = Path.Combine(directory.Path, "moved");
        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<IOException>(() => File.Move(path, other));
            Assert.Equal("original", file.ReadAllText());
            return;
        }

        File.Move(path, other);
        if (replacement == "file")
        {
            File.WriteAllText(path, "original");
            File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(other));
        }
        else if (replacement == "link")
        {
            File.CreateSymbolicLink(path, other);
        }
        file.WriteAllText("changed");
        Assert.Equal("changed", file.ReadAllText());
        file.Dispose();
        Assert.Equal("changed", File.ReadAllText(other));
        switch (replacement)
        {
            case "missing":
                Assert.False(File.Exists(path));
                break;
            case "file":
                Assert.Equal("original", File.ReadAllText(path));
                break;
            case "link":
                Assert.Equal(other, new FileInfo(path).LinkTarget);
                break;
        }
    }
}
