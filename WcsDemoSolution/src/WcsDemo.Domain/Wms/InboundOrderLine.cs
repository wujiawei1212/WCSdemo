using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>入库单明细：物料、数量与目标库位。</summary>
public sealed class InboundOrderLine : Entity
{
    private InboundOrderLine()
    {
    }

    internal InboundOrderLine(long itemId, int quantity)
    {
        if (itemId < 1)
            throw new DomainException("入库明细必须关联物料");
        if (quantity <= 0)
            throw new DomainException("入库数量必须大于 0");

        ItemId = itemId;
        Quantity = quantity;
    }

    public long InboundOrderId { get; private set; }

    public long ItemId { get; private set; }

    public int Quantity { get; private set; }

    /// <summary>分配的目标上架库位编号（未分配前为空）。</summary>
    public long? TargetLocationId { get; private set; }

    /// <summary>分配目标库位；只允许分配一次。</summary>
    public void AssignTarget(long locationId)
    {
        if (TargetLocationId is not null)
            throw new DomainException("入库明细已分配目标库位");
        if (locationId < 1)
            throw new DomainException("目标库位无效");
        TargetLocationId = locationId;
    }
}
