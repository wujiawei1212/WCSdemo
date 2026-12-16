namespace WcsDemo.Contracts.Devices;

/// <summary>设备状态快照。</summary>
/// <param name="DeviceId">设备唯一编号。</param>
/// <param name="DeviceType">设备类型。</param>
/// <param name="State">设备运行状态。</param>
/// <param name="Position">当前网格坐标（1-based）；未定位或固定设备未上报时可为 <c>null</c>。</param>
/// <param name="BatteryLevel">当前电量百分比（0–100）；提升机与输送线等非电池设备为 <c>null</c>。</param>
/// <param name="ChargingState">当前充电状态（仅穿梭车使用）。</param>
/// <param name="IsLoaded">载货标志：穿梭车与输送线表示是否载有容器；提升机映射其独立载货状态 <c>HasCargo</c>，不表示轿厢内载有穿梭车。</param>
/// <param name="InHoist">穿梭车是否位于提升机轿厢内。</param>
/// <param name="HoistId">所在提升机设备编号；仅当 <paramref name="InHoist"/> 为 <c>true</c> 时有值。</param>
public sealed record DeviceStatus(
    string DeviceId,
    DeviceType DeviceType,
    DeviceState State,
    Position? Position = null,
    double? BatteryLevel = null,
    ChargingState ChargingState = ChargingState.NotCharging,
    bool IsLoaded = false,
    bool InHoist = false,
    string? HoistId = null);
