namespace ZStack.Extensions.Tests;

public sealed class StringTests
{
    [Fact]
    public void JsonRootKindsAreCheckedAndReturnedNodesCanBeRead()
    {
        Assert.True("""{"name":"测试"}""".TryToJsonObject(out var obj));
        Assert.Equal("测试", obj["name"]!.GetValue<string>());
        Assert.True("[1,2]".TryToJsonArray(out var list));
        Assert.Equal(2, list[1]!.GetValue<int>());
        Assert.True("true".TryToJsonValue(out var scalar));
        Assert.True(scalar.GetValue<bool>());
        Assert.False("[]".TryToJsonValue(out _));
        Assert.False("{}".TryToJsonArray(out _));
        Assert.False("false".TryToJsonObject(out _));
    }

    [Fact]
    public void InvalidJsonNullsDuplicateNamesAndUnpairedSurrogatesReturnFalse()
    {
        string?[] invalid = [null, "null", "", " ", "{", "[1,]", """{"x":1,"x":2}""", "\"\ud800\""];
        foreach (var json in invalid)
        {
            Assert.False(json.TryToJsonObject(out var obj));
            Assert.Null(obj);
            Assert.False(json.TryToJsonArray(out var array));
            Assert.Null(array);
            Assert.False(json.TryToJsonValue(out var value));
            Assert.Null(value);
        }
    }

    [Fact]
    public void MobileShapeUsesOnlyAsciiDigits()
    {
        Assert.True("13800000000".IsValidMobile());
        Assert.False("12800000000".IsValidMobile());
        Assert.False("1380000000９".IsValidMobile());
        Assert.False("13800000000\n".IsValidMobile());
        Assert.False(((string?)null).IsValidMobile());
    }

    [Fact]
    public void EmailsMustBeSingleAddressesWithDottedDomains()
    {
        Assert.True("user+tag@example.test".IsValidEmail());
        Assert.False("User <user@example.test>".IsValidEmail());
        Assert.False("user@localhost".IsValidEmail());
        Assert.False("user@example.test,other@example.test".IsValidEmail());
        Assert.False(((string?)null).IsValidEmail());
    }

    [Theory]
    [InlineData("000000200002290010", true)]
    [InlineData("00000020000229007X", true)]
    [InlineData("00000020000229007x", true)]
    [InlineData("000000200102290018", false)]
    [InlineData("000000200002290019", false)]
    [InlineData("0000002000022900a0", false)]
    [InlineData("0000002000022900", false)]
    [InlineData(null, false)]
    public void IdCardFormatChecksBirthDateAndCheckDigit(string? text, bool valid)
        => Assert.Equal(valid, text.IsValidIdCard());
}
