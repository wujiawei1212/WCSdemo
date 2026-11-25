namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>网格绘制配置：默认值 + 逐格覆盖。</summary>
public sealed record GridSpec
{
    public GridCellType DefaultType { get; init; } = GridCellType.Location;

    public IReadOnlyList<GridDirection> DefaultConnectivity { get; init; } =
        [GridDirection.East, GridDirection.West];

    public IReadOnlyList<GridCellSpec>? Cells { get; init; }
}

/// <summary>单个网格单元的覆盖配置。</summary>
public sealed record GridCellSpec(
    int Layer,
    int Row,
    int Column,
    GridCellType Type,
    IReadOnlyList<GridDirection>? Connectivity = null);
