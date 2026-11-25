using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>出库单明细：物料、数量与分配的容器/源库位。</summary>
public sealed class OutboundOrderLine : Entity
{
    private OutboundOrderLine()
    {
    }

    internal OutboundOrderLine(long itemId, int quantity)
    {
        if (itemId < 1)
            throw new DomainException("出库明细必须关联物料");
        if (quantity <= 0)
            throw new DomainException("出库数量必须大于 0");

        ItemId = itemId;
        Quantity = quantity;
    }

    public long OutboundOrderId { get; private set; }

    public long ItemId { get; private set; }

    public int Quantity { get; private set; }

    public long? ContainerId { get; private set; }

    public long? SourceLocationId { get; private set; }

    /// <summary>分配库存：绑定容器与源库位，只允许一次。</summary>
    public void Reserve(long containerId, long sourceLocationId)
    {
        if (ContainerId is not null)
            throw new DomainException("出库明细已分配库存");
        if (containerId < 1 || sourceLocationId < 1)
            throw new DomainException("分配参数无效");

        ContainerId = containerId;
        SourceLocationId = sourceLocationId;
    }
}
