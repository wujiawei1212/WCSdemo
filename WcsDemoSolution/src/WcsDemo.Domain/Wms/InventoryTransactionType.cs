namespace WcsDemo.Domain.Wms;

/// <summary>库存流水类型。</summary>
public enum InventoryTransactionType
{
    /// <summary>采购/生产入库上架。</summary>
    Inbound,

    /// <summary>销售/领用出库下架。</summary>
    Outbound,

    /// <summary>业务库内移库。</summary>
    Move,

    /// <summary>清障移库暂存至缓冲位。</summary>
    Clearance,

    /// <summary>清障恢复归还原库位。</summary>
    Restore,

    /// <summary>人工介入盘点或异常调整。</summary>
    ManualAdjust,
}
