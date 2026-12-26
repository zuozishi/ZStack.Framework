using System.Text.Json;

namespace ZStack.Serialization.Json.Tests;

public sealed class TimeZoneTests
{
    [Fact]
    public void UtcAndLocalUseTheirOwnZonesAndUnspecifiedRequiresAnExplicitZone()
    {
        var unspecified = new DateTime(1970, 1, 1, 8, 0, 0);
        var zone = TimeZoneInfo.CreateCustomTimeZone("East", TimeSpan.FromHours(8), "East", "East");
        var options = Configure(zone);
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(unspecified, Configure(null)));
        Assert.Equal("0", JsonSerializer.Serialize(unspecified, options));
        Assert.Equal("28800", JsonSerializer.Serialize(unspecified, Configure(TimeZoneInfo.Utc)));
        Assert.Equal("0", JsonSerializer.Serialize(DateTime.UnixEpoch, options));

        var local = new DateTime(2024, 1, 15, 12, 0, 0, DateTimeKind.Local);
        var expected = new DateTimeOffset(local).ToUnixTimeSeconds();
        Assert.Equal(expected, JsonSerializer.SerializeToElement(local, options).GetInt64());
        Assert.Equal("0", JsonSerializer.Serialize(DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromHours(-4)), options));
    }

    [Fact]
    public void UnspecifiedTimeZoneOnlyChangesHowDateTimeIsWritten()
    {
        var options = new JsonSerializerOptions().UseZStackJson(settings =>
        {
            settings.DateTimeFormat = "yyyy-MM-dd HH:mm:ss";
            settings.UnspecifiedTimeZone = TimeZoneInfo.CreateCustomTimeZone("East", TimeSpan.FromHours(8), "East", "East");
        });
        var text = JsonSerializer.Serialize(new DateTime(1970, 1, 1, 8, 0, 0), options);
        Assert.Equal("\"1970-01-01 00:00:00\"", text);
        var date = JsonSerializer.Deserialize<DateTime>(text, options);
        Assert.Equal(DateTime.UnixEpoch, date);
        Assert.Equal(DateTimeKind.Utc, date.Kind);
    }

    [Fact]
    public void OffsetOverflowCannotSilentlyClampToMinOrMax()
    {
        var east = TimeZoneInfo.CreateCustomTimeZone("East", TimeSpan.FromHours(1), "East", "East");
        var west = TimeZoneInfo.CreateCustomTimeZone("West", TimeSpan.FromHours(-1), "West", "West");
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(DateTime.MinValue, Configure(east)));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(DateTime.MaxValue, Configure(west)));
        Assert.Equal("-62135596800", JsonSerializer.Serialize(DateTime.MinValue, Configure(TimeZoneInfo.Utc)));
        Assert.Equal("253402300799", JsonSerializer.Serialize(DateTime.MaxValue, Configure(TimeZoneInfo.Utc)));
    }

    [Fact]
    public void RejectsMissingAndAmbiguousLocalTimesButAcceptsExplicitOffset()
    {
        var two = new DateTime(1, 1, 1, 2, 0, 0);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2024, 1, 1), new DateTime(2024, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(two, 3, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(two, 10, 1));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.Zero, "Test", "Std", "Dst", [rule]);
        var options = Configure(zone);
        var gap = new DateTime(2024, 3, 1, 2, 30, 0);
        var overlap = new DateTime(2024, 10, 1, 1, 30, 0);
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(gap, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(overlap, options));
        var instant = new DateTimeOffset(overlap, TimeSpan.FromHours(1));
        Assert.Equal(instant.ToUnixTimeSeconds(), JsonSerializer.SerializeToElement(instant, options).GetInt64());
    }

    private static JsonSerializerOptions Configure(TimeZoneInfo? zone) =>
        new JsonSerializerOptions().UseZStackJson(settings =>
        {
            settings.UnixTimeUnit = UnixTimeUnit.Seconds;
            settings.UnspecifiedTimeZone = zone;
        });
}
