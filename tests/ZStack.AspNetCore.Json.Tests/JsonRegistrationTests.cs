using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ZStack.Serialization.Json;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;
using MvcJsonOptions = Microsoft.AspNetCore.Mvc.JsonOptions;

namespace ZStack.AspNetCore.Json.Tests;

public sealed class JsonRegistrationTests
{
    [Fact]
    public void Configuration_is_validated_once_and_snapshotted_per_host()
    {
        var services = new ServiceCollection();
        var calls = 0;
        ZStackJsonOptions? captured = null;
        var registered = services.AddZStackJson(settings =>
        {
            calls++;
            captured = settings;
            settings.UnixTimeUnit = UnixTimeUnit.Seconds;
        });
        Assert.Same(services, registered);
        Assert.NotNull(captured);
        captured.UnixTimeUnit = UnixTimeUnit.Milliseconds;
        using var first = services.BuildServiceProvider();
        using var second = new ServiceCollection().AddZStackJson(
            settings => settings.UnixTimeUnit = UnixTimeUnit.Milliseconds).BuildServiceProvider();

        var instant = DateTime.UnixEpoch.AddMilliseconds(1250);
        Assert.Equal("1", JsonSerializer.Serialize(instant, GetHttp(first)));
        Assert.Equal("1250", JsonSerializer.Serialize(instant, GetMvc(second)));
        Assert.Equal("1", JsonSerializer.Serialize(instant, GetMvc(first)));
        Assert.Equal("1250", JsonSerializer.Serialize(instant, GetHttp(second)));
        Assert.Equal(1, calls);
        Assert.Equal("\"1970-01-01T00:00:01.25Z\"", JsonSerializer.Serialize(instant));
    }

    [Fact]
    public void Invalid_settings_leave_no_registrations_and_duplicate_registration_fails()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentNullException>(() => services.AddZStackJson(null!));
        Assert.Throws<ArgumentException>(() => services.AddZStackJson(options =>
        {
            options.DateTimeFormat = "yyyy-MM-dd";
            options.UnixTimeUnit = UnixTimeUnit.Seconds;
        }));
        Assert.Empty(services);
        services.AddZStackJson(options => options.UnixTimeUnit = UnixTimeUnit.Seconds);
        Assert.Throws<InvalidOperationException>(() => services.AddZStackJson(
            options => options.UnixTimeUnit = UnixTimeUnit.Milliseconds));
    }

    [Fact]
    public void Native_configuration_and_custom_converters_keep_precedence_in_either_registration_order()
    {
        var services = new ServiceCollection();
        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            o.SerializerOptions.Converters.Add(new CustomDate());
        });
        services.AddZStackJson(o => o.UnixTimeUnit = UnixTimeUnit.Seconds);
        services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.WriteIndented = true);
        using var provider = services.BuildServiceProvider();
        var http = GetHttp(provider);
        var mvc = GetMvc(provider);
        Assert.NotSame(http, mvc);
        Assert.True(mvc.WriteIndented);
        Assert.Equal("{\"placed_at\":\"custom\",\"paid_at\":0}", JsonSerializer.Serialize(
            new { PlacedAt = DateTime.UnixEpoch, PaidAt = DateTimeOffset.UnixEpoch }, http));
        Assert.Equal("0", JsonSerializer.Serialize(DateTime.UnixEpoch, mvc));
    }

    private static JsonSerializerOptions GetHttp(IServiceProvider sp) =>
        sp.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions;

    private static JsonSerializerOptions GetMvc(IServiceProvider sp) =>
        sp.GetRequiredService<IOptions<MvcJsonOptions>>().Value.JsonSerializerOptions;

    private sealed class CustomDate : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue("custom");
    }
}
