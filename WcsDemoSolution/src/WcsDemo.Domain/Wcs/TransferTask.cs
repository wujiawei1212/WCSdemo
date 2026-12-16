using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wcs;

/// <summary>WCS 传输任务：入库/出库/移库/清障/恢复。</summary>
public sealed class TransferTask : Entity
{
    private TransferTask()
    {
    }

    /// <summary>创建 WCS 传输任务（初始状态为 <see cref="TransferTaskStatus.Queued"/>）。</summary>
    public TransferTask(
        string taskNo,
        TransferTaskType type,
        int priority,
        string sourceCode,
        string targetCode,
        string? orderNo = null,
        long? parentTaskId = null)
    {
        if (string.IsNullOrWhiteSpace(taskNo))
            throw new DomainException("任务号不能为空");
        if (priority < 0)
            throw new DomainException("任务优先级不能为负");
        if (string.IsNullOrWhiteSpace(sourceCode))
            throw new DomainException("任务起点不能为空");
        if (string.IsNullOrWhiteSpace(targetCode))
            throw new DomainException("任务终点不能为空");
        if (parentTaskId is <= 0)
            throw new DomainException("父任务编号无效");

        TaskNo = taskNo;
        Type = type;
        Priority = priority;
        SourceCode = sourceCode;
        TargetCode = targetCode;
        OrderNo = orderNo;
        ParentTaskId = parentTaskId;
        CreatedAt = BeijingTime.Now;
    }

    public string TaskNo { get; private set; } = null!;

    public TransferTaskType Type { get; private set; }

    /// <summary>调度优先级（数值越大越优先）。</summary>
    public int Priority { get; private set; }

    public TransferTaskStatus Status { get; private set; } = TransferTaskStatus.Queued;

    public string SourceCode { get; private set; } = null!;

    public string TargetCode { get; private set; } = null!;

    /// <summary>关联的业务单据号（入库/出库/移库单）。</summary>
    public string? OrderNo { get; private set; }

    /// <summary>清障/恢复任务关联的父任务；其余为空。</summary>
    public long? ParentTaskId { get; private set; }

    public int RerouteCount { get; private set; }

    /// <summary>父任务等待其清障子任务全部完成。</summary>
    public bool WaitingForClearance { get; private set; }

    public string? ErrorCode { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public DateTime? StartedAt { get; private set; }

    public DateTime? FinishedAt { get; private set; }

    /// <summary>开始执行任务（Queued → Executing，等待清障期间禁止开始）。</summary>
    public void Start()
    {
        if (Status != TransferTaskStatus.Queued)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能开始");
        if (WaitingForClearance)
            throw new DomainException($"任务 {TaskNo} 仍在等待清障完成");

        Status = TransferTaskStatus.Executing;
        StartedAt = BeijingTime.Now;
    }

    /// <summary>标记任务完成（Executing → Completed）。</summary>
    public void Complete()
    {
        if (Status != TransferTaskStatus.Executing)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能完成");

        Status = TransferTaskStatus.Completed;
        FinishedAt = BeijingTime.Now;
    }

    /// <summary>出库任务货物送达出库口后进入等待取货状态，等待人工确认取走。</summary>
    public void MarkWaitingPickup()
    {
        if (Type != TransferTaskType.Outbound)
            throw new DomainException($"任务 {TaskNo} 类型为 {Type}，仅出库任务可标记等待取货");
        if (Status != TransferTaskStatus.Executing)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能标记等待取货");

        Status = TransferTaskStatus.WaitingPickup;
    }

    /// <summary>人工确认取货后将任务置为已完成。</summary>
    public void ConfirmPickup()
    {
        if (Status != TransferTaskStatus.WaitingPickup)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能确认取货");

        Status = TransferTaskStatus.Completed;
        FinishedAt = BeijingTime.Now;
    }

    /// <summary>标记任务失败并记录故障码（Queued/Executing → Failed）。</summary>
    public void Fail(string errorCode)
    {
        if (Status is not (TransferTaskStatus.Queued or TransferTaskStatus.Executing))
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能标记失败");
        if (string.IsNullOrWhiteSpace(errorCode))
            throw new DomainException("失败必须记录故障码");

        Status = TransferTaskStatus.Failed;
        ErrorCode = errorCode;
        FinishedAt = BeijingTime.Now;
    }

    /// <summary>取消任务（如闲时充电被业务任务抢占）：仅允许从排队或执行中状态取消。</summary>
    public void Cancel(string? reason = null)
    {
        if (Status is not (TransferTaskStatus.Queued or TransferTaskStatus.Executing))
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能取消");

        Status = TransferTaskStatus.Cancelled;
        WaitingForClearance = false;
        ErrorCode = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        FinishedAt = BeijingTime.Now;
    }

    /// <summary>人工清障后重新下发：失败 → 排队；可选保留等待清障标记。</summary>
    public void Requeue(bool waitingForClearance = false)
    {
        if (Status != TransferTaskStatus.Failed)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能重新下发");

        Status = TransferTaskStatus.Queued;
        ErrorCode = null;
        StartedAt = null;
        FinishedAt = null;
        WaitingForClearance = waitingForClearance;
    }

    /// <summary>父任务标记为等待清障，期间不允许开始。</summary>
    public void MarkWaitingForClearance()
    {
        if (Status != TransferTaskStatus.Queued)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能等待清障");
        if (WaitingForClearance)
            throw new DomainException($"任务 {TaskNo} 已在等待清障");

        WaitingForClearance = true;
    }

    /// <summary>清障任务全部完成后解除等待。</summary>
    public void ClearanceFinished()
    {
        if (!WaitingForClearance)
            throw new DomainException($"任务 {TaskNo} 未在等待清障");
        if (Status != TransferTaskStatus.Queued)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能解除清障等待");

        WaitingForClearance = false;
    }

    /// <summary>累加一次等待超时改道计数。</summary>
    public void RecordReroute() => RerouteCount++;
}
