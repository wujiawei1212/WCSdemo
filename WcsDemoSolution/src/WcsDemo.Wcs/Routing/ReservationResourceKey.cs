using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>空间预约资源类型（覆盖单元格、充电桩、缓冲位、提升机与输送线口 7 类资源）。</summary>
public enum ReservationResourceType
{
    Cell,
    ChargingStation,
    Buffer,
    HoistAccess,
    HoistCabin,
    HoistShaft,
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
    public static ReservationResourceKey Cell(GridCoord coord) =>
        new(ReservationResourceType.Cell, coord.Layer, coord.Row, coord.Column, null);

    public static ReservationResourceKey ChargingStation(GridCoord coord) =>
        new(ReservationResourceType.ChargingStation, coord.Layer, coord.Row, coord.Column, null);

    public static ReservationResourceKey Buffer(GridCoord coord) =>
        new(ReservationResourceType.Buffer, coord.Layer, coord.Row, coord.Column, null);

    public static ReservationResourceKey HoistAccess(string hoistId, int layer) =>
        new(ReservationResourceType.HoistAccess, layer, 0, 0, hoistId.ToUpperInvariant());

    public static ReservationResourceKey HoistCabin(string hoistId) =>
        new(ReservationResourceType.HoistCabin, 0, 0, 0, hoistId.ToUpperInvariant());

    public static ReservationResourceKey HoistShaft(string hoistId) =>
        new(ReservationResourceType.HoistShaft, 0, 0, 0, hoistId.ToUpperInvariant());

    public static ReservationResourceKey ConveyorPort(string conveyorId) =>
        new(ReservationResourceType.ConveyorPort, 0, 0, 0, conveyorId.Trim().ToUpperInvariant());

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
