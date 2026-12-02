namespace WcsDemo.Domain.Wms;

/// <summary>库存流水类型。</summary>
public enum InventoryTransactionType
{
    Inbound,
    Outbound,
    Move,
    Clearance,
    Restore,
    ManualAdjust,
}
