using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZStack.Serialization.Json.Tests;

public sealed class UnixTimeTests
{
    [Theory]
    [InlineData(-10_000_001L, "-2", "-1001")]
    [InlineData(-1L, "-1", "-1")]
    [InlineData(0L, "0", "0")]
    [InlineData(9_999L, "0", "0")]
    [InlineData(19_999_999L, "1", "1999")]
    public void WritesFloorInTheExplicitUnitRegardlessOfOffset(long ticks, string seconds, string milliseconds)
    {
        var date = DateTime.UnixEpoch.AddTicks(ticks);
        var instant = new DateTimeOffset(date).ToOffset(TimeSpan.FromMinutes(345));
        var secondOptions = Configure(UnixTimeUnit.Seconds);
        var millisecondOptions = Configure(UnixTimeUnit.Milliseconds);

        Assert.Equal(seconds, JsonSerializer.Serialize(date, secondOptions));
        Assert.Equal(seconds, JsonSerializer.Serialize(instant, secondOptions));
        Assert.Equal(milliseconds, JsonSerializer.Serialize(date, millisecondOptions));
        Assert.Equal(milliseconds, JsonSerializer.Serialize(instant, millisecondOptions));
    }

    [Theory]
    [InlineData(UnixTimeUnit.Seconds, -62_135_596_800L)]
    [InlineData(UnixTimeUnit.Seconds, 253_402_300_799L)]
    [InlineData(UnixTimeUnit.Seconds, 1L)]
    [InlineData(UnixTimeUnit.Milliseconds, -62_135_596_800_000L)]
    [InlineData(UnixTimeUnit.Milliseconds, 253_402_300_799_999L)]
    [InlineData(UnixTimeUnit.Milliseconds, 1L)]
    public void NumbersAndQuotedNumbersReadAsUtcAndWriteAsNumbers(UnixTimeUnit unit, long timestamp)
    {
        var options = Configure(unit);
        var expected = unit == UnixTimeUnit.Seconds
            ? DateTimeOffset.FromUnixTimeSeconds(timestamp) : DateTimeOffset.FromUnixTimeMilliseconds(timestamp);
        var number = timestamp.ToString(CultureInfo.InvariantCulture);
        foreach (var json in new[] { number, JsonSerializer.Serialize(number) })
        {
            var date = JsonSerializer.Deserialize<DateTime>(json, options);
            var instant = JsonSerializer.Deserialize<DateTimeOffset>(json, options);
            Assert.Equal(expected.UtcDateTime, date);
            Assert.Equal(DateTimeKind.Utc, date.Kind);
            Assert.Equal(expected, instant);
            Assert.Equal(TimeSpan.Zero, instant.Offset);
            Assert.Equal(number, JsonSerializer.Serialize(date, options));
            Assert.Equal(number, JsonSerializer.Serialize(instant, options));
        }
    }

    [Theory]
    [InlineData(UnixTimeUnit.Seconds, "-62135596801")]
    [InlineData(UnixTimeUnit.Seconds, "253402300800")]
    [InlineData(UnixTimeUnit.Milliseconds, "-62135596800001")]
    [InlineData(UnixTimeUnit.Milliseconds, "253402300800000")]
    [InlineData(UnixTimeUnit.Seconds, "9223372036854775808")]
    [InlineData(UnixTimeUnit.Milliseconds, "-9223372036854775809")]
    public void RejectsOutOfRangeWithoutClampingOrEchoingInput(UnixTimeUnit unit, string number)
    {
        var options = Configure(unit);
        foreach (var json in new[] { number, JsonSerializer.Serialize(number) })
        {
            var error = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DateTimeOffset?>(json, options));
            Assert.DoesNotContain(number, error.ToString());
        }
    }

    [Theory]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("1e3")]
    [InlineData("0.5")]
    [InlineData("\"\"")]
    [InlineData("\"1.0\"")]
    [InlineData("\"1e3\"")]
    [InlineData("\"- 1\"")]
    [InlineData("\" 42\"")]
    [InlineData("\"+1\"")]
    [InlineData("\"1\\u0000\"")]
    [InlineData("\"private value\"")]
    public void RejectsInvalidTimestampInsteadOfReturningDefault(string json)
    {
        var options = Configure(UnixTimeUnit.Milliseconds);
        var error = Assert.Throws<JsonException>(
            () => JsonSerializer.Deserialize<DateTime?[]>($"[null,{json}]", options));
        Assert.Equal("$[1]", error.Path);
        Assert.DoesNotContain("private value", error.ToString());
    }

    [Fact]
    public void NullIsOnlyValidForNullableProperties()
    {
        var options = Configure(UnixTimeUnit.Seconds);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DateTime>("null", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DateTimeOffset>("null", options));
        Assert.Equal("[null,0]", JsonSerializer.Serialize<DateTime?[]>([null, DateTime.UnixEpoch], options));
        var dates = JsonSerializer.Deserialize<DateTimeOffset?[]>("[null,\"0\"]", options);
        Assert.Equal([null, DateTimeOffset.UnixEpoch], dates);
    }

    [Fact]
    public void AttributesOverrideSerializerOptionsAndAllowMixedUnits()
    {
        var options = Configure(UnixTimeUnit.Milliseconds);
        var model = JsonSerializer.Deserialize<Payload>("""{"Seconds":"-1","Milliseconds":-1000,"Optional":null}""", options);
        Assert.NotNull(model);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(-1), model.Seconds);
        Assert.Equal(DateTime.UnixEpoch.AddSeconds(-1), model.Milliseconds);
        Assert.Null(model.Optional);
        Assert.Equal("""{"Seconds":-1,"Milliseconds":-1000,"Optional":null}""", JsonSerializer.Serialize(model, options));
        var json = JsonSerializer.Serialize(new Payload(DateTimeOffset.UnixEpoch, null, DateTime.UnixEpoch.AddSeconds(2)));
        Assert.Equal("""{"Seconds":0,"Milliseconds":null,"Optional":2}""", json);
    }

    [Fact]
    public void DictionaryKeysUseDecimalTextInTheSameUnit()
    {
        var options = Configure(UnixTimeUnit.Milliseconds);
        var times = new Dictionary<DateTimeOffset, DateTime> { [DateTimeOffset.UnixEpoch.AddMilliseconds(-1)] = DateTime.UnixEpoch };
        var json = JsonSerializer.Serialize(times, options);
        Assert.Equal("""{"-1":0}""", json);
        Assert.Equal(times, JsonSerializer.Deserialize<Dictionary<DateTimeOffset, DateTime>>(json, options));
    }

    private static JsonSerializerOptions Configure(UnixTimeUnit unit) =>
        new JsonSerializerOptions().UseZStackJson(settings => settings.UnixTimeUnit = unit);

    private sealed record Payload(
        [property: JsonConverter(typeof(UnixSecondsConverter))] DateTimeOffset Seconds,
        [property: JsonConverter(typeof(UnixMillisecondsConverter))] DateTime? Milliseconds,
        [property: JsonConverter(typeof(UnixSecondsConverter))] DateTime? Optional);
}
