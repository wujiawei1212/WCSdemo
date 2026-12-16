using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局中的单个网格单元。</summary>
public sealed class GridCell : Entity
{
    private GridCell()
    {
    }

    /// <summary>创建布局网格单元。</summary>
    public GridCell(
        long layoutVersionId,
        int layer,
        int row,
        int column,
        GridCellKind kind,
        GridDirection connectivity)
    {
        if (layoutVersionId < 1)
            throw new DomainException("网格单元必须关联布局版本");
        if (layer < 1 || row < 1 || column < 1)
            throw new DomainException("网格坐标必须从 1 开始");

        LayoutVersionId = layoutVersionId;
        Layer = layer;
        Row = row;
        Column = column;
        Kind = kind;
        Connectivity = connectivity;
    }

    public long LayoutVersionId { get; private set; }

    public int Layer { get; private set; }

    public int Row { get; private set; }

    public int Column { get; private set; }

    /// <summary>网格功能类型。</summary>
    public GridCellKind Kind { get; private set; }

    /// <summary>四向通行联通掩码。</summary>
    public GridDirection Connectivity { get; private set; }

    /// <summary>更新网格功能类型与四向联通属性。</summary>
    public void Update(GridCellKind kind, GridDirection connectivity)
    {
        Kind = kind;
        Connectivity = connectivity;
    }
}
