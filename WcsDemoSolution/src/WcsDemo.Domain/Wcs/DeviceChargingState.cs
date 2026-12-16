namespace WcsDemo.Domain.Wcs;

/// <summary>设备充电状态（与协议层 ChargingState 对齐）。</summary>
public enum DeviceChargingState
{
    /// <summary>未在充电。</summary>
    NotCharging,

    /// <summary>正在充电中。</summary>
    Charging,

    /// <summary>已充至目标电量。</summary>
    FullyCharged,
}
