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

    /// <summary>分配锁定的在库容器编号。</summary>
    public long? ContainerId { get; private set; }

    /// <summary>分配锁定的源货位编号。</summary>
    public long? SourceLocationId { get; private set; }

    /// <summary>分配的目标出库输送线/出库口编号（可选）。</summary>
    public string? TargetConveyorId { get; private set; }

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

    /// <summary>分配目标出库口编号。</summary>
    public void AssignConveyor(string conveyorId)
    {
        if (string.IsNullOrWhiteSpace(conveyorId))
            throw new DomainException("出库口编号不能为空");

        var normalized = conveyorId.Trim();
        if (normalized.Length > 32)
            throw new DomainException("出库口编号长度不能超过 32");

        TargetConveyorId = normalized;
    }
}
