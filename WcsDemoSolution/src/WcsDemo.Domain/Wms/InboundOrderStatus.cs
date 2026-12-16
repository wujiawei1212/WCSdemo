namespace WcsDemo.Domain.Wms;

/// <summary>入库单状态。</summary>
public enum InboundOrderStatus
{
    /// <summary>已创建，尚未下发执行。</summary>
    Created,

    /// <summary>正在收货上架中。</summary>
    Receiving,

    /// <summary>全部明细已入库完成。</summary>
    Completed,

    /// <summary>已取消。</summary>
    Cancelled,
}
