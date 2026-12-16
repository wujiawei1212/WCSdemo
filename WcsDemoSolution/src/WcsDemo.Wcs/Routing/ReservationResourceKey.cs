using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>空间预约资源类型（覆盖单元格、充电桩、缓冲位、提升机与输送线口 7 类资源）。</summary>
public enum ReservationResourceType
{
    /// <summary>普通网格单元（含物理占用与前方滑动窗口预约）。</summary>
    Cell,
    /// <summary>按精确坐标标识的充电桩独占位。</summary>
    ChargingStation,
    /// <summary>暂存缓冲位独占资源。</summary>
    Buffer,
    /// <summary>指定提升机在特定楼层的井道接驳口。</summary>
    HoistAccess,
    /// <summary>提升机轿厢独占权（防止多车同时进梯）。</summary>
    HoistCabin,
    /// <summary>提升机井道升降运行独占权。</summary>
    HoistShaft,
    /// <summary>输送线接驳口独占权（按业务任务生命周期锁定，防多任务争抢同一站台）。</summary>
    ConveyorPort,
}

/// <summary>空间预约性质。</summary>
public enum ReservationKind
{
    /// <summary>车辆当前实际停靠占用的物理格。</summary>
    Physical,

    /// <summary>分段移动路径的前瞻预约窗口。</summary>
    Window,

    /// <summary>独占型资源（充电桩、提升机轿厢、井道、井道口、输送线口等）。</summary>
    Exclusive,
}

/// <summary>不可变的空间预约资源键。</summary>
public readonly record struct ReservationResourceKey(
    ReservationResourceType Type,
    int Layer,
    int Row,
    int Column,
    string? HoistId)
{
    /// <summary>构造网格单元资源键。</summary>
    public static ReservationResourceKey Cell(GridCoord coord) =>
        new(ReservationResourceType.Cell, coord.Layer, coord.Row, coord.Column, null);

    /// <summary>构造精确充电桩坐标资源键。</summary>
    public static ReservationResourceKey ChargingStation(GridCoord coord) =>
        new(ReservationResourceType.ChargingStation, coord.Layer, coord.Row, coord.Column, null);

    /// <summary>构造缓冲位坐标资源键。</summary>
    public static ReservationResourceKey Buffer(GridCoord coord) =>
        new(ReservationResourceType.Buffer, coord.Layer, coord.Row, coord.Column, null);

    /// <summary>构造指定提升机特定楼层井道口资源键。</summary>
    public static ReservationResourceKey HoistAccess(string hoistId, int layer) =>
        new(ReservationResourceType.HoistAccess, layer, 0, 0, hoistId.ToUpperInvariant());

    /// <summary>构造提升机轿厢资源键。</summary>
    public static ReservationResourceKey HoistCabin(string hoistId) =>
        new(ReservationResourceType.HoistCabin, 0, 0, 0, hoistId.ToUpperInvariant());

    /// <summary>构造提升机井道资源键。</summary>
    public static ReservationResourceKey HoistShaft(string hoistId) =>
        new(ReservationResourceType.HoistShaft, 0, 0, 0, hoistId.ToUpperInvariant());

    /// <summary>构造输送线口资源键（归一化大小写避免因编号大小写差异导致锁失效）。</summary>
    public static ReservationResourceKey ConveyorPort(string conveyorId) =>
        new(ReservationResourceType.ConveyorPort, 0, 0, 0, conveyorId.Trim().ToUpperInvariant());

    /// <summary>格式化为统一的可读资源标识字符串（用于日志、监控面板与等待原因诊断）。</summary>
    public string ToKeyString() => Type switch
    {
        ReservationResourceType.Cell => $"Cell({Layer},{Row},{Column})",
        ReservationResourceType.ChargingStation => $"ChargingStation({Layer},{Row},{Column})",
        ReservationResourceType.Buffer => $"Buffer({Layer},{Row},{Column})",
        ReservationResourceType.HoistAccess => $"HoistAccess({HoistId},{Layer})",
        ReservationResourceType.HoistCabin => $"HoistCabin({HoistId})",
        ReservationResourceType.HoistShaft => $"HoistShaft({HoistId})",
        ReservationResourceType.ConveyorPort => $"ConveyorPort({HoistId})",
        _ => Type.ToString(),
    };

    public override string ToString() => ToKeyString();
}

/// <summary>单条活动空间预约记录。</summary>
public sealed record ReservationEntry(
    ReservationResourceKey Resource,
    string DeviceId,
    long? TaskId,
    ReservationKind Kind,
    StepDirection Direction,
    DateTimeOffset AcquiredAt);
