namespace WcsDemo.Contracts.Devices;

/// <summary>设备类型。</summary>
public enum DeviceType
{
    /// <summary>四向穿梭车。</summary>
    Shuttle,

    /// <summary>输送线。</summary>
    Conveyor,

    /// <summary>提升机。</summary>
    Lift,
}

/// <summary>设备运行状态。</summary>
public enum DeviceState
{
    /// <summary>离线或未连接。</summary>
    Offline,

    /// <summary>空闲可用。</summary>
    Idle,

    /// <summary>正在执行步骤命令。</summary>
    Busy,

    /// <summary>正在充电。</summary>
    Charging,

    /// <summary>设备故障，需清障复位后恢复。</summary>
    Fault,
}

/// <summary>充电状态。</summary>
public enum ChargingState
{
    /// <summary>未在充电。</summary>
    NotCharging,

    /// <summary>正在充电中。</summary>
    Charging,

    /// <summary>已充至目标电量。</summary>
    FullyCharged,
}
