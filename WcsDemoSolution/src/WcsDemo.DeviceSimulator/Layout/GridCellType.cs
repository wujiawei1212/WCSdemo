namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>网格单元类型。</summary>
public enum GridCellType
{
    /// <summary>普通货架库位格。</summary>
    Location,

    /// <summary>巷道/通道格，不可存放货物。</summary>
    Aisle,

    /// <summary>充电桩格，穿梭车空闲停留时自动充电（未抑制且未达目标电量时）。</summary>
    ChargingStation,

    /// <summary>缓存位/过渡格。</summary>
    Buffer,

    /// <summary>提升机井道口格；普通移动禁止进入或借道，仅允许通过 EnterHoist/ExitHoist 进出。</summary>
    HoistAccess,

    /// <summary>输送线交接格（必须位于第 1 层网格边界并与唯一输送线设备绑定）。</summary>
    Conveyor,
}

/// <summary>四向联通方向标志位。</summary>
[Flags]
public enum GridConnection
{
    /// <summary>无任何方向联通。</summary>
    None = 0,
    /// <summary>向北（Row - 1）。</summary>
    North = 1,
    /// <summary>向东（Column + 1）。</summary>
    East = 2,
    /// <summary>向南（Row + 1）。</summary>
    South = 4,
    /// <summary>向西（Column - 1）。</summary>
    West = 8,
}

/// <summary>单个方向，用于布局 JSON 的可读配置。</summary>
public enum GridDirection
{
    /// <summary>北（Row - 1）。</summary>
    North,
    /// <summary>东（Column + 1）。</summary>
    East,
    /// <summary>南（Row + 1）。</summary>
    South,
    /// <summary>西（Column - 1）。</summary>
    West,
}
