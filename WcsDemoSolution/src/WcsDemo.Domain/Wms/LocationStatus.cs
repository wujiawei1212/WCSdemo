namespace WcsDemo.Domain.Wms;

/// <summary>库位状态：空闲/占用/空位锁定/有货预留/禁用。</summary>
public enum LocationStatus
{
    Free,
    Occupied,
    Locked,
    Reserved,
    Disabled,
}
