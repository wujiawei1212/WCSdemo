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
        DateTime? occurredAt = null)
    {
        if (itemId < 1)
            throw new DomainException("库存流水必须关联物料");
        if (quantity <= 0)
            throw new DomainException("库存流水数量必须大于 0");

        Type = type;
        ItemId = itemId;
        Quantity = quantity;
        ContainerId = containerId;
        FromLocationId = fromLocationId;
        ToLocationId = toLocationId;
        OrderNo = orderNo;
        OccurredAt = occurredAt ?? DateTime.UtcNow;
    }

    public InventoryTransactionType Type { get; private set; }

    public long ItemId { get; private set; }

    public int Quantity { get; private set; }

    public long? ContainerId { get; private set; }

    public long? FromLocationId { get; private set; }

    public long? ToLocationId { get; private set; }

    public string? OrderNo { get; private set; }

    public DateTime OccurredAt { get; private set; }
}
