namespace WcsDemo.Domain.Layout;

/// <summary>网格单元类型。</summary>
public enum GridCellKind
{
    /// <summary>货位格（对应 WMS <see cref="WcsDemo.Domain.Wms.Location"/>）。</summary>
    Location,

    /// <summary>巷道/主通道格。</summary>
    Aisle,

    /// <summary>充电桩格（穿梭车停靠充电位）。</summary>
    ChargingStation,

    /// <summary>清障缓冲暂存格。</summary>
    Buffer,

    /// <summary>提升机井道衔接格（穿梭车由此进出轿厢）。</summary>
    HoistAccess,

    /// <summary>输送线接口格（入库接驳或出库放货）。</summary>
    Conveyor,
}
