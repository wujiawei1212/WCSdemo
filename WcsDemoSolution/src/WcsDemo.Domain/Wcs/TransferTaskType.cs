namespace WcsDemo.Domain.Wcs;

/// <summary>WCS 任务类型。</summary>
public enum TransferTaskType
{
    /// <summary>入库搬运：从入库输送线入库口运至目标库位。</summary>
    Inbound,

    /// <summary>出库搬运：从源库位运至出库输送线出库口。</summary>
    Outbound,

    /// <summary>库内移库：从源库位运至目标库位。</summary>
    Move,

    /// <summary>清障移库：将阻挡穿梭车通行的在库容器暂存至同层缓冲位。</summary>
    Clearance,

    /// <summary>恢复移库：将清障暂存的容器从缓冲位还原至原库位。</summary>
    Restore,

    /// <summary>低电量充电：穿梭车前往充电桩补充电量。</summary>
    Charge,

    /// <summary>满电离桩：穿梭车充满后驶离充电桩释放充电位。</summary>
    LeaveCharger,

    /// <summary>闲时主动充电：穿梭车空闲达阈值后自动充电（可被业务任务抢占取消）。</summary>
    IdleCharge,

    /// <summary>离口避让：空车驶离输送线接口格，避免阻塞后续入/出库输送。</summary>
    LeaveConveyor,

    /// <summary>冲突避让：空闲穿梭车让出通道格以解除阻塞或死锁。</summary>
    Yield,
}
