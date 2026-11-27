using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>入库单。</summary>
public sealed class InboundOrder : Entity
{
    private readonly List<InboundOrderLine> _lines = [];

    private InboundOrder()
    {
    }

    public InboundOrder(string orderNo)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("入库单号不能为空");
        if (orderNo.Length > 32)
            throw new DomainException("单号长度不能超过 32");

        OrderNo = orderNo;
        CreatedAt = DateTime.UtcNow;
    }

    public string OrderNo { get; private set; } = null!;

    public InboundOrderStatus Status { get; private set; } = InboundOrderStatus.Created;

    public DateTime CreatedAt { get; private set; }

    public IReadOnlyCollection<InboundOrderLine> Lines => _lines;

    public InboundOrderLine AddLine(long itemId, int quantity)
    {
        if (Status != InboundOrderStatus.Created)
            throw new DomainException($"入库单 {OrderNo} 已开始收货，不能再添加明细");

        var line = new InboundOrderLine(itemId, quantity);
        _lines.Add(line);
        return line;
    }

    public void StartReceiving()
    {
        if (Status != InboundOrderStatus.Created)
            throw new DomainException($"入库单 {OrderNo} 当前状态 {Status} 不能开始收货");
        if (_lines.Count == 0)
            throw new DomainException($"入库单 {OrderNo} 没有明细，不能开始收货");
        Status = InboundOrderStatus.Receiving;
    }

    public void Complete()
    {
        if (Status != InboundOrderStatus.Receiving)
            throw new DomainException($"入库单 {OrderNo} 当前状态 {Status} 不能完成");
        Status = InboundOrderStatus.Completed;
    }

    public void Cancel()
    {
        if (Status is not (InboundOrderStatus.Created or InboundOrderStatus.Receiving))
            throw new DomainException($"入库单 {OrderNo} 当前状态 {Status} 不能取消");
        Status = InboundOrderStatus.Cancelled;
    }
}
