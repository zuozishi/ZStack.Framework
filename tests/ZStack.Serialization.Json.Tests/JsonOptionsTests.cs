using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZStack.Serialization.Json.Tests;

public sealed class JsonOptionsTests
{
    [Fact]
    public void OptingOutLeavesNativeJsonAndCallerDefaultsAlone()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.Same(options, options.UseZStackJson());
        Assert.Empty(options.Converters);
        Assert.Equal("""{"startTime":"1970-01-01T00:00:00Z"}""",
            JsonSerializer.Serialize(new { StartTime = DateTime.UnixEpoch }, options));

        var seconds = new JsonSerializerOptions().UseZStackJson(s => s.UnixTimeUnit = UnixTimeUnit.Seconds);
        Assert.Equal("0", JsonSerializer.Serialize(DateTime.UnixEpoch, seconds));
        Assert.Equal("\"1970-01-01T00:00:00Z\"", JsonSerializer.Serialize(DateTime.UnixEpoch));
    }

    [Fact]
    public void PreservesExistingConvertersAndSerializerPolicies()
    {
        var custom = new CustomConverter();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.WriteAsString,
            Converters = { custom }
        };
        var returned = options.UseZStackJson(s => s.UnixTimeUnit = UnixTimeUnit.Seconds);
        Assert.Same(options, returned);
        Assert.Same(custom, options.Converters[0]);
        var value = new
        {
            ItemId = 2, StartTime = DateTime.UnixEpoch, Optional = (DateTime?)DateTime.UnixEpoch,
            EndTime = DateTimeOffset.UnixEpoch, Missing = (string?)null
        };
        Assert.Equal("""{"itemId":"2","startTime":"custom","optional":"custom","endTime":0}""",
            JsonSerializer.Serialize(value, options));
        Assert.Equal(DateTime.UnixEpoch, JsonSerializer.Deserialize<DateTime?>("\"custom\"", options));
    }

    [Fact]
    public void SameConfigurationIsIdempotentAndConflictsDoNotChangeTheOriginalContract()
    {
        static void Seconds(ZStackJsonOptions settings) => settings.UnixTimeUnit = UnixTimeUnit.Seconds;
        var options = new JsonSerializerOptions().UseZStackJson(Seconds);
        var original = Assert.Single(options.Converters);
        options.UseZStackJson(Seconds);
        Assert.Throws<InvalidOperationException>(() => options.UseZStackJson(s => s.UnixTimeUnit = UnixTimeUnit.Milliseconds));
        Assert.Throws<InvalidOperationException>(() => options.UseZStackJson(s => s.DateTimeFormat = "O"));
        Assert.Throws<InvalidOperationException>(() => options.UseZStackJson(s =>
        {
            s.UnixTimeUnit = UnixTimeUnit.Seconds;
            s.UnspecifiedTimeZone = TimeZoneInfo.Utc;
        }));
        Assert.Same(original, Assert.Single(options.Converters));
        Assert.Equal("1", JsonSerializer.Serialize(DateTime.UnixEpoch.AddSeconds(1), options));
    }

    [Fact]
    public void RejectsInvalidSettingsBeforeMutatingOptions()
    {
        var options = new JsonSerializerOptions();
        Assert.Throws<ArgumentException>(() => options.UseZStackJson(s =>
        {
            s.DateTimeFormat = "yyyy-MM-dd";
            s.UnixTimeUnit = UnixTimeUnit.Seconds;
        }));
        Assert.Throws<ArgumentException>(() => options.UseZStackJson(s => s.UnspecifiedTimeZone = TimeZoneInfo.Utc));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.UseZStackJson(s => s.UnixTimeUnit = (UnixTimeUnit)2));
        Assert.Empty(options.Converters);
        Assert.Throws<ArgumentNullException>(() => JsonSerializerOptionsExtensions.UseZStackJson(null!));
        Assert.Throws<InvalidOperationException>(
            () => JsonSerializerOptions.Default.UseZStackJson(s => s.UnixTimeUnit = UnixTimeUnit.Seconds));
    }

    [Fact]
    public async Task SnapshotCanBeAppliedToIndependentOptionsAndUsedConcurrently()
    {
        var settings = new ZStackJsonOptions { UnixTimeUnit = UnixTimeUnit.Seconds, UnspecifiedTimeZone = TimeZoneInfo.Utc };
        var seconds = settings.CreateConfigurator();
        settings.UnixTimeUnit = UnixTimeUnit.Milliseconds;
        var milliseconds = settings.CreateConfigurator();
        settings.UnspecifiedTimeZone = null;

        var value = new DateTime(1970, 1, 1, 0, 0, 1);
        var first = new JsonSerializerOptions();
        var second = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var third = new JsonSerializerOptions();
        seconds(first);
        seconds(second);
        milliseconds(third);
        await Parallel.ForEachAsync(Enumerable.Range(0, 32), TestContext.Current.CancellationToken, (_, _) =>
        {
            Assert.Equal("""{"StartTime":1}""", JsonSerializer.Serialize(new { StartTime = value }, first));
            Assert.Equal("""{"startTime":1}""", JsonSerializer.Serialize(new { StartTime = value }, second));
            Assert.Equal("1000", JsonSerializer.Serialize(value, third));
            return ValueTask.CompletedTask;
        });
    }

    [Fact]
    public void SchemaToolsCanIdentifyTheActiveTimestampContract()
    {
        var options = new JsonSerializerOptions().UseZStackJson(s => s.DateTimeFormat = "O");
        options.MakeReadOnly(populateMissingResolver: true);
        var date = Assert.IsAssignableFrom<IZStackJsonTimeConverter>(options.GetTypeInfo(typeof(DateTime)).Converter);
        Assert.Equal("O", date.DateTimeFormat);
        Assert.Null(date.UnixTimeUnit);

        var properties = options.GetTypeInfo(typeof(MixedDates)).Properties;
        var required = Assert.IsAssignableFrom<IZStackJsonTimeConverter>(properties[0].CustomConverter);
        Assert.Equal(UnixTimeUnit.Seconds, required.UnixTimeUnit);
        var optional = Assert.IsAssignableFrom<IZStackJsonTimeConverter>(properties[1].CustomConverter);
        Assert.Equal(UnixTimeUnit.Milliseconds, optional.UnixTimeUnit);
    }

    private sealed record MixedDates(
        [property: JsonConverter(typeof(UnixSecondsConverter))] DateTime Start,
        [property: JsonConverter(typeof(UnixMillisecondsConverter))] DateTimeOffset? End);

    private sealed class CustomConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetString() == "custom" ? DateTime.UnixEpoch : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
            => writer.WriteStringValue("custom");
    }
}
