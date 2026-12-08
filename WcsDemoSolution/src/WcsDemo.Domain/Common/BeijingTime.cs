namespace WcsDemo.Domain.Common;

/// <summary>
/// 统一中国北京时间（UTC+8，固定偏移、无夏令时）时间工具。
/// 所有业务落库与展示时间戳统一以北京时间墙钟值（<see cref="DateTimeKind.Unspecified"/>）存储，
/// 避免 MySQL datetime(6) 读取丢失时区标记或跨容器/浏览器时区导致 8 小时偏差。
/// </summary>
public static class BeijingTime
{
    /// <summary>中国标准时间（UTC+8）固定偏移量。</summary>
    public static readonly TimeSpan Offset = TimeSpan.FromHours(8);

    /// <summary>当前北京时间（<see cref="DateTimeKind.Unspecified"/>）。</summary>
    public static DateTime Now => FromUtc(DateTime.UtcNow);

    /// <summary>当前北京时间（携带 +08:00 偏移的 <see cref="DateTimeOffset"/>）。</summary>
    public static DateTimeOffset NowOffset => DateTimeOffset.UtcNow.ToOffset(Offset);

    /// <summary>将 UTC 时间转换为北京时间（<see cref="DateTimeKind.Unspecified"/>）。</summary>
    public static DateTime FromUtc(DateTime utcDateTime) =>
        DateTime.SpecifyKind(
            utcDateTime.Kind == DateTimeKind.Local
                ? utcDateTime.ToUniversalTime().Add(Offset)
                : utcDateTime.Add(Offset),
            DateTimeKind.Unspecified);

    /// <summary>将 <see cref="DateTimeOffset"/> 转换为北京时间（<see cref="DateTimeKind.Unspecified"/>）。</summary>
    public static DateTime FromDateTimeOffset(DateTimeOffset value) =>
        DateTime.SpecifyKind(value.ToOffset(Offset).DateTime, DateTimeKind.Unspecified);

    /// <summary>
    /// 将任意 <see cref="DateTime"/> 归一化为北京时间（<see cref="DateTimeKind.Unspecified"/>）：
    /// <list type="bullet">
    /// <item><see cref="DateTimeKind.Utc"/>：加 8 小时转为北京时间；</item>
    /// <item><see cref="DateTimeKind.Local"/>：先转 UTC 再加 8 小时转为北京时间；</item>
    /// <item><see cref="DateTimeKind.Unspecified"/>：视为已是北京时间，直接保留墙钟值。</item>
    /// </list>
    /// </summary>
    public static DateTime Normalize(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => DateTime.SpecifyKind(value.Add(Offset), DateTimeKind.Unspecified),
        DateTimeKind.Local => DateTime.SpecifyKind(value.ToUniversalTime().Add(Offset), DateTimeKind.Unspecified),
        _ => value,
    };

    /// <summary>将业务时间包装为带 +08:00 偏移的 <see cref="DateTimeOffset"/>（供 API / SignalR 输出明确时区）。</summary>
    public static DateTimeOffset ToOffset(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => new DateTimeOffset(value, TimeSpan.Zero).ToOffset(Offset),
        DateTimeKind.Local => new DateTimeOffset(value).ToOffset(Offset),
        _ => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), Offset),
    };
}
