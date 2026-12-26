using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TimeUnit = ZStack.Serialization.Json.UnixTimeUnit;

namespace ZStack.Serialization.Json;

/// <summary>供 JSON Schema 和 OpenAPI 等工具识别时间转换器实际写出的格式。</summary>
public interface IZStackJsonTimeConverter
{
    /// <summary>字符串模式的日期时间格式。Unix 模式下为 null。</summary>
    string? DateTimeFormat { get; }

    /// <summary>数字模式的时间戳单位。字符串模式下为 null。</summary>
    UnixTimeUnit? UnixTimeUnit { get; }
}

/// <summary>为 DateTime 和 DateTimeOffset 创建共享相同时间规则的转换器。</summary>
public class JsonTimeConverter : JsonConverterFactory, IZStackJsonTimeConverter
{
    private readonly bool _preserveOffset;

    /// <summary>按指定单位读写 Unix 时间戳。读入后使用 UTC。</summary>
    public JsonTimeConverter(UnixTimeUnit unit, TimeZoneInfo? unspecifiedTimeZone = null)
    {
        if (!Enum.IsDefined(unit))
        {
            throw new ArgumentOutOfRangeException(nameof(unit));
        }

        UnixTimeUnit = unit;
        UnspecifiedTimeZone = unspecifiedTimeZone;
    }

    /// <summary>使用固定区域格式。无偏移格式按 UTC 读写，完整偏移格式保留 DateTimeOffset 的偏移量。</summary>
    public JsonTimeConverter(string format, TimeZoneInfo? unspecifiedTimeZone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        _preserveOffset = ValidateFormat(format);
        DateTimeFormat = format;
        UnspecifiedTimeZone = unspecifiedTimeZone;
    }

    /// <inheritdoc/>
    public string? DateTimeFormat { get; }

    /// <inheritdoc/>
    public UnixTimeUnit? UnixTimeUnit { get; }

    /// <summary>写入未指定 Kind 的 DateTime 时使用的来源时区。</summary>
    public TimeZoneInfo? UnspecifiedTimeZone { get; }

    // 属性上的转换器要直接处理可空类型，以便 CustomConverter 保留该属性指定的单位。
    // 选项上的转换器交给框架包装，这样先注册的 DateTime 转换器也会作用于 DateTime?。
    private protected bool IncludeNullable { get; init; }

    /// <inheritdoc/>
    public sealed override bool CanConvert(Type typeToConvert) =>
        typeToConvert == typeof(DateTime) || typeToConvert == typeof(DateTimeOffset) ||
        IncludeNullable && (typeToConvert == typeof(DateTime?) || typeToConvert == typeof(DateTimeOffset?));

    /// <inheritdoc/>
    public sealed override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        if (typeToConvert == typeof(DateTime))
        {
            return new Converter<DateTime>(this, static value => value.UtcDateTime, ToInstant);
        }
        if (typeToConvert == typeof(DateTimeOffset))
        {
            return new Converter<DateTimeOffset>(this, static value => value, static value => value);
        }
        if (IncludeNullable && typeToConvert == typeof(DateTime?))
        {
            return new Converter<DateTime?>(this, static value => value.UtcDateTime, value => ToInstant(value!.Value));
        }
        if (IncludeNullable && typeToConvert == typeof(DateTimeOffset?))
        {
            return new Converter<DateTimeOffset?>(this, static value => value, static value => value!.Value);
        }
        throw new ArgumentException("时间转换器仅支持 DateTime 和 DateTimeOffset。", nameof(typeToConvert));
    }

    private static bool ValidateFormat(string format)
    {
        // 用带半小时偏移的闰日验证年月日和偏移精度，避免将字符串字面量误判为格式说明符。
        var sample = new DateTimeOffset(2184, 2, 29, 16, 37, 28, TimeSpan.FromMinutes(330));
        try
        {
            var text = sample.ToString(format, CultureInfo.InvariantCulture);
            if (DateTimeOffset.TryParseExact(text, format, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var result) && result.Date == sample.Date &&
                (result.Offset == TimeSpan.Zero || result.Offset == sample.Offset))
            {
                return result.Offset == sample.Offset;
            }
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("时间格式无效。", nameof(format), exception);
        }
        throw new ArgumentException("请指定可读写完整年月日的格式。若包含偏移，请保留偏移分钟。", nameof(format));
    }

    private DateTimeOffset ToInstant(DateTime value)
    {
        if (value.Kind == DateTimeKind.Utc)
        {
            return new DateTimeOffset(value);
        }

        var zone = value.Kind == DateTimeKind.Local ? TimeZoneInfo.Local : UnspecifiedTimeZone
            ?? throw new JsonException("未指定 Kind 的日期时间需要配置 UnspecifiedTimeZone。");
        var local = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
        {
            throw new JsonException("本地时间不存在或对应多个偏移，请核对后使用 DateTimeOffset。");
        }
        try
        {
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new JsonException("转换后的 UTC 时间超出范围。");
        }
    }

    private DateTimeOffset Read(ref Utf8JsonReader reader)
    {
        if (DateTimeFormat is { } format)
        {
            if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName &&
                reader.GetString() is { } text &&
                DateTimeOffset.TryParseExact(text, format, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var result) &&
                // 两个运行时对 24:00 等非规范输入的处理不同。只接受能按原格式写回的文本。
                (text == result.ToString(format, CultureInfo.InvariantCulture) ||
                 result.Offset == TimeSpan.Zero && text == result.UtcDateTime.ToString(format, CultureInfo.InvariantCulture)))
            {
                return result;
            }
            throw new JsonException("日期时间字符串与指定格式不匹配。");
        }

        var timestamp = ReadTimestamp(ref reader);
        try
        {
            return UnixTimeUnit == TimeUnit.Seconds
                ? DateTimeOffset.FromUnixTimeSeconds(timestamp)
                : DateTimeOffset.FromUnixTimeMilliseconds(timestamp);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new JsonException("Unix 时间戳超出日期时间范围。");
        }
    }

    private static long ReadTimestamp(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var value))
        {
            return value;
        }
        if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName)
        {
            var text = reader.GetString().AsSpan();
            var digits = text.StartsWith('-') ? text[1..] : text;
            if (!digits.ContainsAnyExceptInRange('0', '9') &&
                long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
            {
                return value;
            }
        }
        throw new JsonException("Unix 时间戳必须是整数或十进制整数字符串。");
    }

    private void Write(Utf8JsonWriter writer, DateTimeOffset value, bool propertyName)
    {
        string text;
        if (DateTimeFormat is { } format)
        {
            text = (_preserveOffset ? value : value.ToUniversalTime()).ToString(format, CultureInfo.InvariantCulture);
        }
        else
        {
            var timestamp = UnixTimeUnit == TimeUnit.Seconds ? value.ToUnixTimeSeconds() : value.ToUnixTimeMilliseconds();
            if (!propertyName)
            {
                writer.WriteNumberValue(timestamp);
                return;
            }
            text = timestamp.ToString(CultureInfo.InvariantCulture);
        }

        if (propertyName)
        {
            writer.WritePropertyName(text);
        }
        else
        {
            writer.WriteStringValue(text);
        }
    }

    private sealed class Converter<T>(JsonTimeConverter settings, Func<DateTimeOffset, T> fromInstant,
        Func<T, DateTimeOffset> toInstant) : JsonConverter<T>, IZStackJsonTimeConverter
    {
        public string? DateTimeFormat => settings.DateTimeFormat;

        public UnixTimeUnit? UnixTimeUnit => settings.UnixTimeUnit;

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => fromInstant(settings.Read(ref reader));

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            => settings.Write(writer, toInstant(value), propertyName: false);

        public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => fromInstant(settings.Read(ref reader));

        public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            => settings.Write(writer, toInstant(value), propertyName: true);
    }
}

/// <summary>可用在 JsonConverter 特性上的 Unix 秒转换器。</summary>
public sealed class UnixSecondsConverter : JsonTimeConverter
{
    /// <summary>按整秒读写当前属性。</summary>
    public UnixSecondsConverter() : base(TimeUnit.Seconds) => IncludeNullable = true;
}

/// <summary>可用在 JsonConverter 特性上的 Unix 毫秒转换器。</summary>
public sealed class UnixMillisecondsConverter : JsonTimeConverter
{
    /// <summary>按整毫秒读写当前属性。</summary>
    public UnixMillisecondsConverter() : base(TimeUnit.Milliseconds) => IncludeNullable = true;
}
