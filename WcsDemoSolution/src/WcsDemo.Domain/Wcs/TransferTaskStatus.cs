namespace WcsDemo.Domain.Wcs;

/// <summary>WCS 任务状态。</summary>
public enum TransferTaskStatus
{
    /// <summary>排队等待调度。</summary>
    Queued,

    /// <summary>正在执行中。</summary>
    Executing,

    /// <summary>出库货物已送达出库口，等待人工确认取货。</summary>
    WaitingPickup,

    /// <summary>任务已成功完成。</summary>
    Completed,

    /// <summary>任务执行失败。</summary>
    Failed,

    /// <summary>任务已取消（如闲时充电被高优业务任务抢占）。</summary>
    Cancelled,
}
