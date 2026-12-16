namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>MySQL 列类型约定常量，统一长文本与高精度时间戳映射。</summary>
internal static class DbTypes
{
    /// <summary>JSON 文本及变长快照载荷列类型（不限长文本，避免截断）。</summary>
    internal const string Json = "longtext";

    /// <summary>微秒精度时间戳列类型（<c>datetime(6)</c>），保证高频事件/流水排序不因秒级碰撞乱序。</summary>
    internal const string Timestamp = "datetime(6)";
}
