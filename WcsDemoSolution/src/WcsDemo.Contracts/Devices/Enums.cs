namespace WcsDemo.Contracts.Devices;

/// <summary>设备类型。</summary>
public enum DeviceType
{
    Shuttle,
    Conveyor,
    Lift,
}

/// <summary>设备运行状态。</summary>
public enum DeviceState
{
    Offline,
    Idle,
    Busy,
    Charging,
    Fault,
}

/// <summary>充电状态。</summary>
public enum ChargingState
{
    NotCharging,
    Charging,
    FullyCharged,
}
