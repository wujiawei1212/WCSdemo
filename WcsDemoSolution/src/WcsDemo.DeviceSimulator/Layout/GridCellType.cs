namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>网格单元类型。</summary>
public enum GridCellType
{
    Location,
    Aisle,
    ChargingStation,
    Buffer,
    HoistAccess,
    Conveyor,
}

/// <summary>四向联通方向。</summary>
[Flags]
public enum GridConnection
{
    None = 0,
    North = 1,
    East = 2,
    South = 4,
    West = 8,
}

/// <summary>单个方向，用于布局 JSON 的可读配置。</summary>
public enum GridDirection
{
    North,
    East,
    South,
    West,
}
