using System.Text.Json;
using WcsDemoWebApi.Common;
using Xunit;

namespace WcsDemoWebApi.Tests;

public class BeijingDateTimeJsonConverterTests
{
    private static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new BeijingDateTimeJsonConverter());
        options.Converters.Add(new BeijingDateTimeOffsetJsonConverter());
        return options;
    }

    [Fact]
    public void DateTime_SerializesWithPlusEightOffset_ForBothUnspecifiedAndUtc()
    {
        var beijingWallClock = new DateTime(2026, 12, 8, 23, 30, 45, DateTimeKind.Unspecified);
        var utcTime = new DateTime(2026, 12, 8, 15, 30, 45, DateTimeKind.Utc);

        var jsonFromWallClock = JsonSerializer.Serialize(beijingWallClock, JsonOptions);
        var jsonFromUtc = JsonSerializer.Serialize(utcTime, JsonOptions);

        Assert.Equal("\"2026-12-08T23:30:45+08:00\"", jsonFromWallClock);
        Assert.Equal("\"2026-12-08T23:30:45+08:00\"", jsonFromUtc);
    }

    [Fact]
    public void DateTime_DeserializesUtcAndOffsetAndBareToBeijingWallClock()
    {
        var fromUtc = JsonSerializer.Deserialize<DateTime>("\"2026-12-08T15:30:45Z\"", JsonOptions);
        var fromOffset = JsonSerializer.Deserialize<DateTime>("\"2026-12-08T23:30:45+08:00\"", JsonOptions);
        var fromBare = JsonSerializer.Deserialize<DateTime>("\"2026-12-08T23:30:45\"", JsonOptions);

        var expected = new DateTime(2026, 12, 8, 23, 30, 45, DateTimeKind.Unspecified);
        Assert.Equal(expected, fromUtc);
        Assert.Equal(expected, fromOffset);
        Assert.Equal(expected, fromBare);
    }

    [Fact]
    public void DateTimeOffset_AlwaysSerializesWithPlusEightOffset()
    {
        var utcOffset = new DateTimeOffset(2026, 12, 8, 15, 30, 45, TimeSpan.Zero);
        var json = JsonSerializer.Serialize(utcOffset, JsonOptions);

        Assert.Equal("\"2026-12-08T23:30:45+08:00\"", json);
    }
}
