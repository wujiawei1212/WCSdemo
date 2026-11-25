namespace WcsDemo.Domain.Wms;

/// <summary>库位状态：空闲/占用/锁定/禁用。</summary>
public enum LocationStatus
{
    Free,
    Occupied,
    Locked,
    Disabled,
}
