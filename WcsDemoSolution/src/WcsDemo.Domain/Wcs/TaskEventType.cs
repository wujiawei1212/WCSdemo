namespace WcsDemo.Domain.Wcs;

/// <summary>任务事件类型（前端时间线与审计）。</summary>
public enum TaskEventType
{
    ReservationWait,
    Reroute,
    Clearance,
    Restore,
    Fault,
    WaitingPickup,
}
