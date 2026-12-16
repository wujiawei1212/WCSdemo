namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>网格绘制配置：默认值 + 逐格覆盖。</summary>
public sealed record GridSpec
{
    /// <summary>未显式覆盖的网格单元默认类型。</summary>
    public GridCellType DefaultType { get; init; } = GridCellType.Location;

    /// <summary>未显式覆盖的网格单元默认四向联通方向。</summary>
    public IReadOnlyList<GridDirection> DefaultConnectivity { get; init; } =
        [GridDirection.East, GridDirection.West];

    /// <summary>需要覆写类型或联通方向的显式单元格列表。</summary>
    public IReadOnlyList<GridCellSpec>? Cells { get; init; }
}

/// <summary>单个网格单元的覆盖配置。</summary>
/// <param name="Layer">层坐标（1-based）。</param>
/// <param name="Row">排坐标（1-based）。</param>
/// <param name="Column">列坐标（1-based）。</param>
/// <param name="Type">单元格类型。</param>
/// <param name="Connectivity">显式联通方向；为 <c>null</c> 时继承 <see cref="GridSpec.DefaultConnectivity"/>。</param>
public sealed record GridCellSpec(
    int Layer,
    int Row,
    int Column,
    GridCellType Type,
    IReadOnlyList<GridDirection>? Connectivity = null);
