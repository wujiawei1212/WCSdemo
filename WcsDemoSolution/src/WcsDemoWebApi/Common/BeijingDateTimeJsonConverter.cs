using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using WcsDemo.Domain.Common;

namespace WcsDemoWebApi.Common;

/// <summary>
/// 统一将 API / SignalR 中的 <see cref="DateTime"/> 序列化为带 +08:00 偏移的中国北京时间 ISO-8601 字符串，
/// 反序列化时统一归一化为北京时间墙钟值（<see cref="DateTimeKind.Unspecified"/>）。
/// </summary>
public sealed class BeijingDateTimeJsonConverter : JsonConverter<DateTime>
{
    /// <summary>读取 JSON 日期时间字符串并按显式时区或北京时间语义归一化。</summary>
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var raw = reader.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                // 仅当文本包含显式时区后缀时才按 DateTimeOffset 跨时区换算，避免把无时区本地输入误当成 UTC。
                if (HasExplicitTimeZone(raw)
                    && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
                {
                    return BeijingTime.FromDateTimeOffset(dto);
                }

                if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                {
                    return BeijingTime.Normalize(dt);
                }
            }
        }

        return BeijingTime.Normalize(reader.GetDateTime());
    }

    /// <summary>强制附加 +08:00 偏移输出，防止客户端将 Unspecified DateTime 误解为浏览器本地时区或 UTC。</summary>
    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(BeijingTime.ToOffset(value));
    }

    // 只检查时间分隔符之后的部分，防止日期段中的 '-' 被误识别为负时区偏移。
    private static bool HasExplicitTimeZone(string raw)
    {
        var tIndex = raw.IndexOf('T');
        if (tIndex < 0)
            tIndex = raw.IndexOf(' ');
        if (tIndex < 0)
            return false;

        var timePart = raw.AsSpan(tIndex + 1);
        return timePart.Contains('Z') || timePart.Contains('z') || timePart.Contains('+') || timePart.Contains('-');
    }
}

/// <summary>
/// 统一将 API / SignalR 中的 <see cref="DateTimeOffset"/> 输出为 +08:00 中国北京时间偏移。
/// </summary>
public sealed class BeijingDateTimeOffsetJsonConverter : JsonConverter<DateTimeOffset>
{
    /// <summary>读取 JSON 中的 <see cref="DateTimeOffset"/> 并转换为 +08:00 偏移。</summary>
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetDateTimeOffset().ToOffset(BeijingTime.Offset);

    /// <summary>将 <see cref="DateTimeOffset"/> 统一按 +08:00 偏移写入 JSON。</summary>
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToOffset(BeijingTime.Offset));
}
