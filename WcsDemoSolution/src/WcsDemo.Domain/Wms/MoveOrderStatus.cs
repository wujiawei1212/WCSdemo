namespace WcsDemo.Domain.Wms;

/// <summary>移库单状态。</summary>
public enum MoveOrderStatus
{
    Created,
    Executing,
    Completed,
    Failed,
    Cancelled,
}
