using System.Net;

namespace ZStack.Exceptions.Tests;

public sealed class AppExceptionTests
{
    private const string Diagnostic = "private-diagnostic";

    [Fact]
    public void BusinessSeparatesPublicMessageAndStatusFromTheErrorCode()
    {
        var cause = new InvalidOperationException(Diagnostic);
        var error = Oops.Business(10001, "订单不存在", 404, cause);

        Assert.Equal(10001, error.ErrorCode);
        Assert.Equal(404, error.StatusCode);
        Assert.Equal("订单不存在", error.PublicMessage);
        Assert.Equal(error.PublicMessage, error.Message);
        Assert.Same(cause, error.InnerException);

        var defaultStatus = Oops.Business(503, "订单已关闭");
        Assert.Equal(503, defaultStatus.ErrorCode);
        Assert.Equal(400, defaultStatus.StatusCode);
        Assert.Equal("订单已关闭", defaultStatus.PublicMessage);
    }

    [Theory]
    [InlineData(400, true)]
    [InlineData(499, true)]
    [InlineData(500, false)]
    [InlineData(599, false)]
    public void BusinessOnlyExposesExplicitClientMessages(int status, bool isPublic)
    {
        var error = Oops.Business(404, "message", status);
        Assert.Equal(404, error.ErrorCode);
        Assert.Equal(status, error.StatusCode);
        Assert.Equal(isPublic ? "message" : null, error.PublicMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(200)]
    [InlineData(399)]
    [InlineData(600)]
    [InlineData(10001)]
    public void BusinessRejectsInvalidStatuses(int status) =>
        Assert.Throws<ArgumentOutOfRangeException>("statusCode", () => Oops.Business(10001, "message", status));

    [Fact]
    public void BusinessRejectsMissingPublicMessages()
    {
        Assert.Throws<ArgumentNullException>("publicMessage", () => Oops.Business(10001, null!));
        Assert.Throws<ArgumentException>("publicMessage", () => Oops.Business(10001, ""));
        Assert.Throws<ArgumentException>("publicMessage", () => Oops.Business(10001, " \t"));
    }

    [Fact]
    public void LegacyConstructorsAndFactoriesPreserveTheOriginalDiagnostics()
    {
        var empty = new AppException();
        Assert.Equal(0, empty.ErrorCode);
        Assert.Empty(empty.ErrorMessage);
        Assert.Equal(500, empty.StatusCode);
        Assert.Null(empty.PublicMessage);

        var cause = new Exception("cause");
        Check(new AppException(Diagnostic), 500, 500);
        Check(new AppException(403, Diagnostic), 403, 403);
        Check(new AppException(10001, Diagnostic, cause), 10001, 500, cause);
        Check(Oops.Oh(Diagnostic), 500, 500);
        Check(Oops.Oh(Diagnostic, cause), 500, 500, cause);
        Check(Oops.Bah(Diagnostic), 400, 400);
        Check(Oops.Bah(Diagnostic, cause), 400, 400, cause);
        Check(Oops.Throw(-1, Diagnostic), -1, 500);
        Check(Oops.Throw(409, Diagnostic, cause), 409, 409, cause);
        Check(Oops.Throw(HttpStatusCode.NotFound, Diagnostic), 404, 404);
        Check(Oops.Throw(HttpStatusCode.BadGateway, Diagnostic, cause), 502, 502, cause);
        Check(Oops.Throw(HttpStatusCode.OK, Diagnostic), 200, 500);

        static void Check(AppException error, int code, int status, Exception? inner = null)
        {
            Assert.Equal(code, error.ErrorCode);
            Assert.Equal(status, error.StatusCode);
            Assert.Equal(Diagnostic, error.ErrorMessage);
            Assert.Equal(Diagnostic, error.Message);
            Assert.Same(inner, error.InnerException);
            Assert.Null(error.PublicMessage);
        }
    }
}
