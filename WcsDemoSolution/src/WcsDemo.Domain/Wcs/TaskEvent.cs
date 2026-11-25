using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wcs;

/// <summary>任务事件（等待预约/改道/清障/恢复/故障），用于时间线与审计。</summary>
public sealed class TaskEvent : Entity
{
    private TaskEvent()
    {
    }

    public TaskEvent(long transferTaskId, TaskEventType type, string detail)
    {
        if (transferTaskId < 1)
            throw new DomainException("任务事件必须关联任务");
        if (detail is null)
            throw new DomainException("任务事件详情不能为 null");

        TransferTaskId = transferTaskId;
        Type = type;
        Detail = detail;
        OccurredAt = DateTime.UtcNow;
    }

    public long TransferTaskId { get; private set; }

    public TaskEventType Type { get; private set; }

    public string Detail { get; private set; } = null!;

    public DateTime OccurredAt { get; private set; }
}
