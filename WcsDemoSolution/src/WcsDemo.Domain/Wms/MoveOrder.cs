using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>移库单：业务移库与清障移库共用。</summary>
public sealed class MoveOrder : Entity
{
    private readonly List<MoveOrderLine> _lines = [];

    private MoveOrder()
    {
    }

    public MoveOrder(string orderNo, long? parentTaskId = null)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("移库单号不能为空");

        OrderNo = orderNo;
        ParentTaskId = parentTaskId;
        CreatedAt = DateTime.UtcNow;
    }

    public string OrderNo { get; private set; } = null!;

    public MoveOrderStatus Status { get; private set; } = MoveOrderStatus.Created;

    /// <summary>清障移库关联的父任务；业务移库为空。</summary>
    public long? ParentTaskId { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public IReadOnlyCollection<MoveOrderLine> Lines => _lines;

    public MoveOrderLine AddLine(long containerId, long sourceLocationId, long targetLocationId)
    {
        if (Status != MoveOrderStatus.Created)
            throw new DomainException($"移库单 {OrderNo} 已开始执行，不能再添加明细");

        var line = new MoveOrderLine(containerId, sourceLocationId, targetLocationId);
        _lines.Add(line);
        return line;
    }

    public void Start()
    {
        if (Status != MoveOrderStatus.Created)
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能开始执行");
        Status = MoveOrderStatus.Executing;
    }

    public void Complete()
    {
        if (Status != MoveOrderStatus.Executing)
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能完成");
        Status = MoveOrderStatus.Completed;
    }

    public void Fail()
    {
        if (Status is not (MoveOrderStatus.Created or MoveOrderStatus.Executing))
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能标记失败");
        Status = MoveOrderStatus.Failed;
    }

    public void Cancel()
    {
        if (Status is not (MoveOrderStatus.Created or MoveOrderStatus.Executing))
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能取消");
        Status = MoveOrderStatus.Cancelled;
    }
}
