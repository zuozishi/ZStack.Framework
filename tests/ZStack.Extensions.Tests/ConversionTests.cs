using System.Globalization;

namespace ZStack.Extensions.Tests;

public sealed class ConversionTests
{
    [Theory]
    [InlineData(-10_000_001L, -2, -1001)]
    [InlineData(-1L, -1, -1)]
    [InlineData(0L, 0, 0)]
    [InlineData(9_999L, 0, 0)]
    [InlineData(15_009_999L, 1, 1500)]
    public void UnixConversionsFloorInTheRequestedUnit(long ticks, long seconds, long milliseconds)
    {
        var utc = DateTime.UnixEpoch.AddTicks(ticks);
        Assert.Equal(seconds, utc.ToTimestampSeconds());
        Assert.Equal(milliseconds, utc.ToTimestampMilliseconds());
    }

    [Fact]
    public void TimestampConversionHonorsKindAndExplicitOffsets()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("East", TimeSpan.FromHours(8), "East", "East");
        var local = new DateTime(1970, 1, 1, 8, 0, 0);
        Assert.Equal(0, local.ToTimestampSeconds(zone));
        Assert.Equal(0, local.ToTimestampMilliseconds(zone));
        Assert.Equal(28_800, local.ToTimestampSeconds(TimeZoneInfo.Utc));
        Assert.Throws<ArgumentNullException>(() => local.ToTimestampSeconds());
        Assert.Throws<ArgumentException>(() => DateTime.UnixEpoch.ToTimestampMilliseconds(zone));
        var machineTime = new DateTime(2024, 1, 15, 12, 0, 0, DateTimeKind.Local);
        Assert.Equal(new DateTimeOffset(machineTime).ToUnixTimeSeconds(), machineTime.ToTimestampSeconds());
        Assert.Throws<ArgumentException>(() => machineTime.ToTimestampSeconds(zone));
    }

    [Fact]
    public void ExtremeTimestampsDoNotOverflowRoundUpOrClamp()
    {
        Assert.Equal(-62_135_596_800, DateTime.MinValue.ToTimestampSeconds(TimeZoneInfo.Utc));
        Assert.Equal(253_402_300_799_999, DateTime.MaxValue.ToTimestampMilliseconds(TimeZoneInfo.Utc));
        var east = TimeZoneInfo.CreateCustomTimeZone("East", TimeSpan.FromHours(1), "East", "East");
        Assert.Throws<ArgumentOutOfRangeException>(() => DateTime.MinValue.ToTimestampMilliseconds(east));
    }

    [Fact]
    public void AmbiguousAndMissingLocalTimesAreRejectedIndependentOfSystemZone()
    {
        var two = new DateTime(1, 1, 1, 2, 0, 0);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2024, 1, 1), new DateTime(2024, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(two, 3, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(two, 10, 1));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.Zero, "Test", "Std", "Dst", [rule]);
        Assert.Throws<ArgumentException>(() => new DateTime(2024, 3, 1, 2, 30, 0).ToTimestampSeconds(zone));
        Assert.Throws<ArgumentException>(() => new DateTime(2024, 10, 1, 1, 30, 0).ToTimestampSeconds(zone));
        var daylight = new DateTime(2024, 7, 1);
        Assert.Equal(new DateTimeOffset(daylight, TimeSpan.FromHours(1)).ToUnixTimeSeconds(),
            daylight.ToTimestampSeconds(zone));
    }

    [Theory]
    [InlineData("2024", "2024-01-01 00:00:00")]
    [InlineData("202402", "2024-02-01 00:00:00")]
    [InlineData("20240229", "2024-02-29 00:00:00")]
    [InlineData("2024022903", "2024-02-29 03:00:00")]
    [InlineData("202402290304", "2024-02-29 03:04:00")]
    [InlineData("20240229030405", "2024-02-29 03:04:05")]
    [InlineData(" 2024-2-29 ", "2024-02-29 00:00:00")]
    [InlineData("2024/2/29 03:04", "2024-02-29 03:04:00")]
    [InlineData("2024-02-29T03:04:05", "2024-02-29 03:04:05")]
    [InlineData("2024-01-24", "2024-01-24 00:00:00")]
    public void DatesDoNotDependOnTheCurrentCalendarOrClock(string input, string expected)
    {
        var result = input.ParseToDateTime();
        Assert.Equal(DateTimeKind.Unspecified, result.Kind);
        Assert.Equal(expected, result.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("12:30")]
    [InlineData("20010229")]
    [InlineData("20240229240000")]
    [InlineData("2024-02-29 24:00")]
    [InlineData("2024-02-29T24:00:00")]
    [InlineData("2024-02-29T03:04:05+08:00")]
    [InlineData("2024-02-29T03:04:05Z")]
    public void InvalidOrOffsetDatesUseCallerFallback(string? input)
    {
        Assert.Equal(DateTime.MinValue, input.ParseToDateTime());
        Assert.Equal(DateTime.UnixEpoch, input.ParseToDateTime(DateTime.UnixEpoch));
    }

    [Fact]
    public void NumbersAndSizesUseInvariantDefaultsAndAcceptExplicitFormatProviders()
    {
        var previous = CultureInfo.CurrentCulture;
        var custom = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        custom.NumberFormat.NumberDecimalSeparator = ",";
        custom.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = custom;
            Assert.Equal(-7, "-7".ToLongOrDefault());
            Assert.Equal(-7, "~7".ToLongOrDefault(provider: custom));
            Assert.Equal(12.5, "1.25e1".ParseToDouble());
            Assert.Equal(-1, "1,25".ParseToDouble(-1));
            Assert.Equal(1.25, "1,25".ParseToDouble(provider: custom));
            Assert.Equal("1.5 KiB", 1536L.GetFriendlySize());
            Assert.Equal("1,5 KiB", 1536L.GetFriendlySize(custom));
            Assert.Equal("amount=1.5", new Dictionary<string, decimal> { ["amount"] = 1.5m }.ToQueryString());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void NumericOverflowNullAndNonFiniteInputsReturnTheFallback()
    {
        Assert.Equal(long.MinValue, "-9223372036854775808".ToLongOrDefault());
        Assert.Equal(7, "9223372036854775808".ToLongOrDefault(7));
        Assert.Equal(7, ((string?)null).ToLongOrDefault(7));
        Assert.Equal(0, "1,000".ToLongOrDefault());
        foreach (var invalid in new[] { "1e999", "NaN", "Infinity", "-Infinity", "bad", null })
        {
            Assert.Equal(-3.5, invalid.ParseToDouble(-3.5));
        }
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KiB")]
    [InlineData(1152, "1.12 KiB")]
    [InlineData(1408, "1.38 KiB")]
    [InlineData(1048575, "1 MiB")]
    [InlineData(long.MaxValue, "8 EiB")]
    public void BinarySizesRoundToEvenAndPromoteTheUnit(long bytes, string expected)
        => Assert.Equal(expected, bytes.GetFriendlySize());

    [Fact]
    public void NegativeByteCountsAreRejected()
        => Assert.Throws<ArgumentOutOfRangeException>(() => (-1L).GetFriendlySize());
}
