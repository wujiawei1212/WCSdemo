using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>库存流水（审计与对账）。</summary>
public sealed class InventoryTransaction : Entity
{
    private InventoryTransaction()
    {
    }

    public InventoryTransaction(
        InventoryTransactionType type,
        long itemId,
        int quantity,
        long? containerId,
        long? fromLocationId,
        long? toLocationId,
        string? orderNo,
        DateTime? occurredAt = null,
        long? fromBufferId = null,
        long? toBufferId = null)
    {
        if (itemId < 1)
            throw new DomainException("库存流水必须关联物料");
        if (quantity <= 0)
            throw new DomainException("库存流水数量必须大于 0");
        if (containerId is < 1 || fromLocationId is < 1 || toLocationId is < 1
            || fromBufferId is < 1 || toBufferId is < 1)
            throw new DomainException("库存流水关联编号无效");
        if (fromLocationId is not null && fromBufferId is not null)
            throw new DomainException("源库位与源缓冲位不能同时指定");
        if (toLocationId is not null && toBufferId is not null)
            throw new DomainException("目标库位与目标缓冲位不能同时指定");

        Type = type;
        ItemId = itemId;
        Quantity = quantity;
        ContainerId = containerId;
        FromLocationId = fromLocationId;
        ToLocationId = toLocationId;
        FromBufferId = fromBufferId;
        ToBufferId = toBufferId;
        OrderNo = orderNo;
        OccurredAt = occurredAt.HasValue ? BeijingTime.Normalize(occurredAt.Value) : BeijingTime.Now;
    }

    public InventoryTransactionType Type { get; private set; }

    public long ItemId { get; private set; }

    public int Quantity { get; private set; }

    public long? ContainerId { get; private set; }

    public long? FromLocationId { get; private set; }

    public long? ToLocationId { get; private set; }

    public long? FromBufferId { get; private set; }

    public long? ToBufferId { get; private set; }

    public string? OrderNo { get; private set; }

    public DateTime OccurredAt { get; private set; }
}
