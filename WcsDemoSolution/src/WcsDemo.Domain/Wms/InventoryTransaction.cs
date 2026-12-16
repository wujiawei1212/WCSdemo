using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>库存流水（审计与对账）。</summary>
public sealed class InventoryTransaction : Entity
{
    private InventoryTransaction()
    {
    }

    /// <summary>创建不可变库存流水记录（起终点区分库位与缓冲位）。</summary>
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
        // 库位与缓冲位属于不同物理表且主键各自自增，同一端必须二选一或同时为空。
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

    /// <summary>源库位编号（与 <see cref="FromBufferId"/> 互斥）。</summary>
    public long? FromLocationId { get; private set; }

    /// <summary>目标库位编号（与 <see cref="ToBufferId"/> 互斥）。</summary>
    public long? ToLocationId { get; private set; }

    /// <summary>源缓冲位编号（对应 BufferPositions.Id，与 <see cref="FromLocationId"/> 互斥）。</summary>
    public long? FromBufferId { get; private set; }

    /// <summary>目标缓冲位编号（对应 BufferPositions.Id，与 <see cref="ToLocationId"/> 互斥）。</summary>
    public long? ToBufferId { get; private set; }

    /// <summary>关联业务单据号（如入库/出库/移库单号）。</summary>
    public string? OrderNo { get; private set; }

    public DateTime OccurredAt { get; private set; }
}
