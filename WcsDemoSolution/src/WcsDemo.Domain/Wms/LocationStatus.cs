namespace WcsDemo.Domain.Wms;

/// <summary>库位状态：空闲/占用/空位锁定/有货预留/禁用。</summary>
public enum LocationStatus
{
    /// <summary>空库位，可用于入库或移入分配。</summary>
    Free,

    /// <summary>已有容器在库占用。</summary>
    Occupied,

    /// <summary>空库位已被入库或移库目标锁定。</summary>
    Locked,

    /// <summary>在库货位已被出库、移库或清障预留。</summary>
    Reserved,

    /// <summary>库位已禁用，不参与调度与分配。</summary>
    Disabled,
}
