using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>展开后的网格单元。</summary>
public sealed record GridCell(Position Position, GridCellType Type, GridConnection Connections);
