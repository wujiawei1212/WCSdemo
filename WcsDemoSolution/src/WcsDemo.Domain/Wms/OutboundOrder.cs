using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>出库单。</summary>
public sealed class OutboundOrder : Entity
{
    private readonly List<OutboundOrderLine> _lines = [];

    private OutboundOrder()
    {
    }

    /// <summary>创建出库单（初始状态为 <see cref="OutboundOrderStatus.Created"/>）。</summary>
    public OutboundOrder(string orderNo)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("出库单号不能为空");
        if (orderNo.Length > 32)
            throw new DomainException("单号长度不能超过 32");

        OrderNo = orderNo;
        CreatedAt = BeijingTime.Now;
    }

    public string OrderNo { get; private set; } = null!;

    public OutboundOrderStatus Status { get; private set; } = OutboundOrderStatus.Created;

    public DateTime CreatedAt { get; private set; }

    public IReadOnlyCollection<OutboundOrderLine> Lines => _lines;

    /// <summary>添加出库明细（仅新建状态允许）。</summary>
    public OutboundOrderLine AddLine(long itemId, int quantity)
    {
        if (Status != OutboundOrderStatus.Created)
            throw new DomainException($"出库单 {OrderNo} 已分配，不能再添加明细");

        var line = new OutboundOrderLine(itemId, quantity);
        _lines.Add(line);
        return line;
    }

    /// <summary>分配库存并锁定明细（Created → Allocated，要求至少有一条明细）。</summary>
    public void Allocate()
    {
        if (Status != OutboundOrderStatus.Created)
            throw new DomainException($"出库单 {OrderNo} 当前状态 {Status} 不能分配");
        if (_lines.Count == 0)
            throw new DomainException($"出库单 {OrderNo} 没有明细，不能分配");
        Status = OutboundOrderStatus.Allocated;
    }

    /// <summary>开始下架拣货（Allocated → Picking）。</summary>
    public void StartPicking()
    {
        if (Status != OutboundOrderStatus.Allocated)
            throw new DomainException($"出库单 {OrderNo} 当前状态 {Status} 不能开始拣货");
        Status = OutboundOrderStatus.Picking;
    }

    /// <summary>标记出库单完成（Picking → Completed）。</summary>
    public void Complete()
    {
        if (Status != OutboundOrderStatus.Picking)
            throw new DomainException($"出库单 {OrderNo} 当前状态 {Status} 不能完成");
        Status = OutboundOrderStatus.Completed;
    }

    /// <summary>取消出库单（仅 Created 或 Allocated 状态允许）。</summary>
    public void Cancel()
    {
        if (Status is not (OutboundOrderStatus.Created or OutboundOrderStatus.Allocated))
            throw new DomainException($"出库单 {OrderNo} 当前状态 {Status} 不能取消");
        Status = OutboundOrderStatus.Cancelled;
    }
}
