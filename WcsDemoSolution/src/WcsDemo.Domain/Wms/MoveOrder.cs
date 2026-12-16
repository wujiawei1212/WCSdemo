using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>移库单：业务移库与清障移库共用。</summary>
public sealed class MoveOrder : Entity
{
    private readonly List<MoveOrderLine> _lines = [];

    private MoveOrder()
    {
    }

    /// <summary>创建移库单（<paramref name="parentTaskId"/> 非空时用于清障/恢复移库）。</summary>
    public MoveOrder(string orderNo, long? parentTaskId = null)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("移库单号不能为空");
        if (orderNo.Length > 32)
            throw new DomainException("单号长度不能超过 32");
        if (parentTaskId is <= 0)
            throw new DomainException("父任务编号无效");

        OrderNo = orderNo;
        ParentTaskId = parentTaskId;
        CreatedAt = BeijingTime.Now;
    }

    public string OrderNo { get; private set; } = null!;

    public MoveOrderStatus Status { get; private set; } = MoveOrderStatus.Created;

    /// <summary>清障移库关联的父任务；业务移库为空。</summary>
    public long? ParentTaskId { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public IReadOnlyCollection<MoveOrderLine> Lines => _lines;

    /// <summary>业务移库明细：库位 → 库位。</summary>
    public MoveOrderLine AddLine(long containerId, long sourceLocationId, long targetLocationId)
    {
        if (Status != MoveOrderStatus.Created)
            throw new DomainException($"移库单 {OrderNo} 已开始执行，不能再添加明细");

        var line = new MoveOrderLine(containerId, sourceLocationId, null, targetLocationId, null);
        _lines.Add(line);
        return line;
    }

    /// <summary>清障移库明细：库位 → 缓冲位。</summary>
    public MoveOrderLine AddClearanceLine(long containerId, long sourceLocationId, long targetBufferId)
    {
        if (Status != MoveOrderStatus.Created)
            throw new DomainException($"移库单 {OrderNo} 已开始执行，不能再添加明细");

        var line = new MoveOrderLine(containerId, sourceLocationId, null, null, targetBufferId);
        _lines.Add(line);
        return line;
    }

    /// <summary>恢复移库明细：缓冲位 → 库位。</summary>
    public MoveOrderLine AddRestoreLine(long containerId, long sourceBufferId, long targetLocationId)
    {
        if (Status != MoveOrderStatus.Created)
            throw new DomainException($"移库单 {OrderNo} 已开始执行，不能再添加明细");

        var line = new MoveOrderLine(containerId, null, sourceBufferId, targetLocationId, null);
        _lines.Add(line);
        return line;
    }

    /// <summary>开始执行移库单（Created → Executing，要求至少有一条明细）。</summary>
    public void Start()
    {
        if (Status != MoveOrderStatus.Created)
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能开始执行");
        if (_lines.Count == 0)
            throw new DomainException($"移库单 {OrderNo} 没有明细，不能开始执行");
        Status = MoveOrderStatus.Executing;
    }

    /// <summary>标记移库单完成（Executing → Completed）。</summary>
    public void Complete()
    {
        if (Status != MoveOrderStatus.Executing)
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能完成");
        Status = MoveOrderStatus.Completed;
    }

    /// <summary>标记移库单失败（Created/Executing → Failed）。</summary>
    public void Fail()
    {
        if (Status is not (MoveOrderStatus.Created or MoveOrderStatus.Executing))
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能标记失败");
        Status = MoveOrderStatus.Failed;
    }

    /// <summary>失败重发恢复执行：仅 Failed 状态可退回 Executing。</summary>
    public void Restart()
    {
        if (Status != MoveOrderStatus.Failed)
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能恢复执行");
        Status = MoveOrderStatus.Executing;
    }

    /// <summary>取消移库单（仅 Created 或 Executing 状态允许）。</summary>
    public void Cancel()
    {
        if (Status is not (MoveOrderStatus.Created or MoveOrderStatus.Executing))
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能取消");
        Status = MoveOrderStatus.Cancelled;
    }
}
