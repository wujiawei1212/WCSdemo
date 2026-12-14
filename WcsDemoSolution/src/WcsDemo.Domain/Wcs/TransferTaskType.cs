namespace WcsDemo.Domain.Wcs;

/// <summary>WCS 任务类型。</summary>
public enum TransferTaskType
{
    Inbound,
    Outbound,
    Move,
    Clearance,
    Restore,
    Charge,
    LeaveCharger,
    IdleCharge,
    LeaveConveyor,
    Yield,
}
