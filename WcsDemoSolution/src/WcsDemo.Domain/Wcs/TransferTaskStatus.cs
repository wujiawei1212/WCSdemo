namespace WcsDemo.Domain.Wcs;

/// <summary>WCS 任务状态。</summary>
public enum TransferTaskStatus
{
    Queued,
    Executing,
    WaitingPickup,
    Completed,
    Failed,
    Cancelled,
}
