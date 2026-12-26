namespace ZStack.Extensions.Tests;

public sealed class ReflectionTests
{
    [Fact]
    public void GenericChecksIncludeTheTypeItselfItsBaseAndItsInterfaces()
    {
        Assert.True(typeof(List<int>).HasImplementedRawGeneric(typeof(List<>)));
        Assert.True(typeof(Numbers).HasImplementedRawGeneric(typeof(List<>)));
        Assert.True(typeof(Numbers).HasImplementedRawGeneric(typeof(IEnumerable<>)));
        Assert.True(typeof(Numbers).HasImplementedRawGeneric(typeof(IList<int>)));
        Assert.False(typeof(Numbers).HasImplementedRawGeneric(typeof(IList<string>)));
        Assert.False(typeof(Numbers).HasImplementedRawGeneric(typeof(Dictionary<,>)));
        Assert.False(((Type?)null).HasImplementedRawGeneric(typeof(List<>)));
        Assert.Throws<ArgumentNullException>(() => typeof(Numbers).HasImplementedRawGeneric(null!));
    }

    [Theory]
    [InlineData(typeof(Task), typeof(void))]
    [InlineData(typeof(ValueTask), typeof(void))]
    [InlineData(typeof(Task<int>), typeof(int))]
    [InlineData(typeof(ValueTask<string>), typeof(string))]
    [InlineData(typeof(Task<Task<int>>), typeof(Task<int>))]
    [InlineData(typeof(TaskFactory<int>), typeof(TaskFactory<int>))]
    [InlineData(typeof(string), typeof(string))]
    public void ReturnTypesUnwrapExactlyOneTaskLayer(Type resultType, Type expected)
    {
        var method = typeof(Func<>).MakeGenericType(resultType).GetMethod("Invoke")!;
        Assert.Equal(expected, method.GetRealReturnType());
    }

    private sealed class Numbers : List<int>;
}
