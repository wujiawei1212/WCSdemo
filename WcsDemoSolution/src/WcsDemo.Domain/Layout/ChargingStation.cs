using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局中的充电桩。</summary>
public sealed class ChargingStation : Entity
{
    private ChargingStation()
    {
    }

    /// <summary>创建布局充电桩实例。</summary>
    public ChargingStation(long layoutVersionId, string code, int layer, int row, int column)
    {
        if (layoutVersionId < 1)
            throw new DomainException("充电桩必须关联布局版本");
        if (string.IsNullOrWhiteSpace(code))
            throw new DomainException("充电桩编号不能为空");
        if (layer < 1 || row < 1 || column < 1)
            throw new DomainException("充电桩坐标必须从 1 开始");

        LayoutVersionId = layoutVersionId;
        Code = code;
        Layer = layer;
        Row = row;
        Column = column;
    }

    public long LayoutVersionId { get; private set; }

    public string Code { get; private set; } = null!;

    public int Layer { get; private set; }

    public int Row { get; private set; }

    public int Column { get; private set; }
}
