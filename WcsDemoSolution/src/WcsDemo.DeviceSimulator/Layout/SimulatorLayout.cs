using System.Text.Json.Serialization;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>模拟器布局：仓库尺寸、设备清单、充电桩、网格与仿真参数。</summary>
public sealed record SimulatorLayout(
    int Version,
    WarehouseSpec Warehouse,
    IReadOnlyList<DeviceSpec> Devices,
    IReadOnlyList<ChargingStationSpec> ChargingStations)
{
    /// <summary>网格绘制配置；缺省时按兼容模式展开。</summary>
    public GridSpec? Grid { get; init; }

    /// <summary>仿真参数；JSON 中缺失时使用默认值。</summary>
    public SimulationParameters Simulation { get; init; } = new();

    /// <summary>由布局来源构建的运行时网格图，不参与 JSON 序列化。</summary>
    [JsonIgnore]
    public GridMap? GridMap { get; init; }
}

/// <summary>仓库尺寸：排数 × 列数 × 层数。</summary>
public sealed record WarehouseSpec(int Rows, int Columns, int Layers);
