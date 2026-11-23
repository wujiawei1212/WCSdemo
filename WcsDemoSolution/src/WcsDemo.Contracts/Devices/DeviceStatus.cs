namespace WcsDemo.Contracts.Devices;

/// <summary>设备状态快照。</summary>
public sealed record DeviceStatus(
    string DeviceId,
    DeviceType DeviceType,
    DeviceState State,
    Position? Position = null,
    double? BatteryLevel = null,
    ChargingState ChargingState = ChargingState.NotCharging);
