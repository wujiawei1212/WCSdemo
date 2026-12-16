namespace WcsDemo.Domain.Wms;

/// <summary>出库单状态。</summary>
public enum OutboundOrderStatus
{
    /// <summary>已创建，待分配库存。</summary>
    Created,

    /// <summary>已按策略分配容器并预留源库位。</summary>
    Allocated,

    /// <summary>正在下架搬运拣货中。</summary>
    Picking,

    /// <summary>全部明细已完成出库与取货确认。</summary>
    Completed,

    /// <summary>已取消。</summary>
    Cancelled,
}
