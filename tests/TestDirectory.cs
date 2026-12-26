namespace ZStack.Tests;

internal sealed class TestDirectory : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ZStack.Tests-");

    public string Path => _directory.FullName;

    public void Write(string relativePath, string content)
    {
        var path = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Dispose()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                _directory.Delete(recursive: true);
                return;
            }
            catch (IOException error) when (OperatingSystem.IsWindows() && attempt < 6 &&
                (error.HResult & 0xffff) is 32 or 33)
            {
                Thread.Sleep(15 << attempt);
            }
        }
    }
}
