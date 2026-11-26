namespace WcsDemo.Domain.Wcs;

/// <summary>设备充电状态（与协议层 ChargingState 对齐）。</summary>
public enum DeviceChargingState
{
    NotCharging,
    Charging,
    FullyCharged,
}
