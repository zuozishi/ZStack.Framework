using System.Globalization;
using System.Text.Json;

namespace ZStack.Serialization.Json.Tests;

public sealed class DateTimeFormatTests
{
    [Fact]
    public void UsesAnInvariantFormatAndNormalizesOffsetFreeStringsToUtc()
    {
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.DateSeparator = ".";
        culture.DateTimeFormat.TimeSeparator = "-";
        try
        {
            CultureInfo.CurrentCulture = culture;
            var options = Configure("yyyy/MM/dd HH:mm:ss.fff");
            var source = new DateTimeOffset(2024, 3, 1, 2, 3, 4, 567, TimeSpan.FromHours(8));
            var json = JsonSerializer.Serialize<DateTimeOffset?>(source, options);
            Assert.Equal("\"2024/02/29 18:03:04.567\"", json);
            var date = JsonSerializer.Deserialize<DateTime>(json, options);
            Assert.Equal(source.UtcDateTime, date);
            Assert.Equal(DateTimeKind.Utc, date.Kind);
            var instant = JsonSerializer.Deserialize<DateTimeOffset>(json, options);
            Assert.True(source.ToUniversalTime().EqualsExact(instant));
            Assert.Equal(json, JsonSerializer.Serialize(date, options));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("O")]
    [InlineData("yyyy-MM-dd HH:mm:ss.fffffff zzz")]
    [InlineData("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK")]
    public void OffsetFormatsPreserveFractionalHourOffsetsAndTicks(string format)
    {
        var options = Configure(format);
        var source = new DateTimeOffset(2024, 2, 29, 12, 34, 56, TimeSpan.FromMinutes(345)).AddTicks(1234567);
        var json = JsonSerializer.Serialize(source, options);
        Assert.Equal(source.ToString(format, CultureInfo.InvariantCulture), JsonSerializer.Deserialize<string>(json));
        Assert.True(source.EqualsExact(JsonSerializer.Deserialize<DateTimeOffset>(json, options)));
        var date = JsonSerializer.Deserialize<DateTime>(json, options);
        Assert.Equal(source.UtcDateTime, date);
        Assert.Equal(DateTimeKind.Utc, date.Kind);
    }

    [Fact]
    public void RoundTripFormatAcceptsUtcDesignatorAndDateOnlyFormatUsesMidnight()
    {
        var utcJson = JsonSerializer.Serialize(DateTime.UnixEpoch.ToString("O", CultureInfo.InvariantCulture));
        Assert.Equal(DateTime.UnixEpoch, JsonSerializer.Deserialize<DateTime>(utcJson, Configure("O")));
        var options = Configure("yyyyMMdd");
        var source = new Dictionary<DateTime, DateTimeOffset?>
        {
            [DateTime.UnixEpoch] = DateTimeOffset.UnixEpoch.AddHours(1),
            [DateTime.UnixEpoch.AddDays(1)] = null
        };
        var json = JsonSerializer.Serialize(source, options);
        Assert.Equal("""{"19700101":"19700101","19700102":null}""", json);
        var result = JsonSerializer.Deserialize<Dictionary<DateTime, DateTimeOffset?>>(json, options);
        Assert.NotNull(result);
        Assert.Equal(DateTimeOffset.UnixEpoch, result[DateTime.UnixEpoch]);
        Assert.Null(result[DateTime.UnixEpoch.AddDays(1)]);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("null")]
    [InlineData("\"2024-02-29T00:00:00Z\"")]
    [InlineData("\"2024/02/29 00:00:00\"")]
    [InlineData("\"2023-02-29 00:00:00\"")]
    [InlineData("\"2024-02-29 24:00:00\"")]
    [InlineData("\"2024-02-29 00:00:00 \"")]
    [InlineData("\"2024-02-29 00:00:00\\u0000\"")]
    public void InvalidTextAndNonStringTokensFailPredictably(string json)
    {
        var options = Configure("yyyy-MM-dd HH:mm:ss");
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DateTime>(json, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DateTimeOffset>(json, options));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Q")]
    [InlineData("yyyy-MM-dd '")]
    [InlineData("HH:mm:ss")]
    [InlineData("yy-MM-dd")]
    [InlineData("yyyy-MM-dd HH:mm:ss zz")]
    public void InvalidOrIncompleteFormatsFailBeforeRegistration(string format)
    {
        var options = new JsonSerializerOptions();
        Assert.Throws<ArgumentException>(() => options.UseZStackJson(settings => settings.DateTimeFormat = format));
        Assert.Empty(options.Converters);
    }

    private static JsonSerializerOptions Configure(string format) =>
        new JsonSerializerOptions().UseZStackJson(settings => settings.DateTimeFormat = format);
}
