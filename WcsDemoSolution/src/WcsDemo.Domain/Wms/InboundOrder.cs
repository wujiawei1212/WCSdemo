using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>入库单。</summary>
public sealed class InboundOrder : Entity
{
    private readonly List<InboundOrderLine> _lines = [];

    private InboundOrder()
    {
    }

    /// <summary>创建入库单（初始状态为 <see cref="InboundOrderStatus.Created"/>）。</summary>
    public InboundOrder(string orderNo, string? sourceConveyorId = null)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("入库单号不能为空");
        if (orderNo.Length > 32)
            throw new DomainException("单号长度不能超过 32");

        OrderNo = orderNo;
        CreatedAt = BeijingTime.Now;

        if (sourceConveyorId is not null)
            BindConveyor(sourceConveyorId);
    }

    public string OrderNo { get; private set; } = null!;

    public InboundOrderStatus Status { get; private set; } = InboundOrderStatus.Created;

    /// <summary>绑定的入库输送线/入库口编号（可选）。</summary>
    public string? SourceConveyorId { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public IReadOnlyCollection<InboundOrderLine> Lines => _lines;

    /// <summary>绑定入库口编号（仅新建状态允许绑定）。</summary>
    public void BindConveyor(string conveyorId)
    {
        if (Status != InboundOrderStatus.Created)
            throw new DomainException($"入库单 {OrderNo} 当前状态 {Status} 不能绑定入库口");
        if (string.IsNullOrWhiteSpace(conveyorId))
            throw new DomainException("入库口编号不能为空");

        var normalized = conveyorId.Trim();
        if (normalized.Length > 32)
            throw new DomainException("入库口编号长度不能超过 32");

        SourceConveyorId = normalized;
    }

    /// <summary>添加入库明细（仅新建状态允许）。</summary>
    public InboundOrderLine AddLine(long itemId, int quantity)
    {
        if (Status != InboundOrderStatus.Created)
            throw new DomainException($"入库单 {OrderNo} 已开始收货，不能再添加明细");

        var line = new InboundOrderLine(itemId, quantity);
        _lines.Add(line);
        return line;
    }

    /// <summary>开始收货上架（Created → Receiving，要求至少有一条明细）。</summary>
    public void StartReceiving()
    {
        if (Status != InboundOrderStatus.Created)
            throw new DomainException($"入库单 {OrderNo} 当前状态 {Status} 不能开始收货");
        if (_lines.Count == 0)
            throw new DomainException($"入库单 {OrderNo} 没有明细，不能开始收货");
        Status = InboundOrderStatus.Receiving;
    }

    /// <summary>标记入库单全部上架完成（Receiving → Completed）。</summary>
    public void Complete()
    {
        if (Status != InboundOrderStatus.Receiving)
            throw new DomainException($"入库单 {OrderNo} 当前状态 {Status} 不能完成");
        Status = InboundOrderStatus.Completed;
    }

    /// <summary>取消入库单（仅 Created 或 Receiving 状态允许）。</summary>
    public void Cancel()
    {
        if (Status is not (InboundOrderStatus.Created or InboundOrderStatus.Receiving))
            throw new DomainException($"入库单 {OrderNo} 当前状态 {Status} 不能取消");
        Status = InboundOrderStatus.Cancelled;
    }
}
