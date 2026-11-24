namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>模拟器布局：仓库尺寸、设备清单、充电桩位置与仿真参数。</summary>
public sealed record SimulatorLayout(
    int Version,
    WarehouseSpec Warehouse,
    IReadOnlyList<DeviceSpec> Devices,
    IReadOnlyList<ChargingStationSpec> ChargingStations)
{
    /// <summary>仿真参数；JSON 中缺失时使用默认值。</summary>
    public SimulationParameters Simulation { get; init; } = new();
}

/// <summary>仓库尺寸：排数 × 列数 × 层数。</summary>
public sealed record WarehouseSpec(int Rows, int Columns, int Layers);
