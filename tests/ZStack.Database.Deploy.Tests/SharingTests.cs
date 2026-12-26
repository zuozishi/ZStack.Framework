namespace ZStack.Database.Deploy.Tests;

public class SharingTests
{
    [Fact]
    public void FileRetryIsBoundedAndRespectsCancellation()
    {
        var count = 0;
        void Move()
        {
            if (++count == 1) throw new IOException("busy", unchecked((int)0x80070020));
        }
        if (OperatingSystem.IsWindows())
        {
            SqliteAdapter.RetrySharingViolation(Move, TestContext.Current.CancellationToken);
            Assert.Equal(2, count);
        }
        else
        {
            Assert.Throws<IOException>(() => SqliteAdapter.RetrySharingViolation(Move, TestContext.Current.CancellationToken));
        }
        count = 0;
        Assert.Throws<IOException>(() => SqliteAdapter.RetrySharingViolation(() =>
        {
            count++;
            throw new IOException("other");
        }, TestContext.Current.CancellationToken));
        Assert.Equal(1, count);
        Assert.Throws<OperationCanceledException>(() =>
            SqliteAdapter.RetrySharingViolation(Move, new CancellationToken(true)));
        Assert.Equal(1, count);
    }
}
