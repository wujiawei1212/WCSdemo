namespace WcsDemo.Domain.Wms;

/// <summary>出库单状态。</summary>
public enum OutboundOrderStatus
{
    Created,
    Allocated,
    Picking,
    Completed,
    Cancelled,
}
