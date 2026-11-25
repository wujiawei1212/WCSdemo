using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局中的单个网格单元。</summary>
public sealed class GridCell : Entity
{
    private GridCell()
    {
    }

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

    public GridCellKind Kind { get; private set; }

    public GridDirection Connectivity { get; private set; }

    public void Update(GridCellKind kind, GridDirection connectivity)
    {
        Kind = kind;
        Connectivity = connectivity;
    }
}
