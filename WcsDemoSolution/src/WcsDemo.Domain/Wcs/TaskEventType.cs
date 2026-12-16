namespace WcsDemo.Domain.Wcs;

/// <summary>任务事件类型（前端时间线与审计）。</summary>
public enum TaskEventType
{
    /// <summary>等待空间资源（网格/轿厢/井道口）预约。</summary>
    ReservationWait,

    /// <summary>等待超时后触发重新路径规划。</summary>
    Reroute,

    /// <summary>触发或执行清障移库。</summary>
    Clearance,

    /// <summary>清障暂存容器恢复归位。</summary>
    Restore,

    /// <summary>任务或设备执行故障。</summary>
    Fault,

    /// <summary>出库送达出库口，等待人工确认取货。</summary>
    WaitingPickup,
}
