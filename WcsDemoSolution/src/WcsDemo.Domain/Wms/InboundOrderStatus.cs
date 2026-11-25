namespace WcsDemo.Domain.Wms;

/// <summary>入库单状态。</summary>
public enum InboundOrderStatus
{
    Created,
    Receiving,
    Completed,
    Cancelled,
}
