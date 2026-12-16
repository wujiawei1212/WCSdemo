using WcsDemo.Contracts.Devices;

namespace WcsDemo.Contracts.Protocol.Messages;

/// <summary>心跳报文。</summary>
public sealed record HeartbeatPayload();

/// <summary>清故障复位报文。</summary>
public sealed record ClearFaultPayload();

/// <summary>主动查询设备状态报文。</summary>
public sealed record StatusQueryPayload();

/// <summary>复位设备至初始默认状态报文。</summary>
public sealed record ResetDevicePayload();

/// <summary>手动覆写输送线状态与载货标志报文。</summary>
/// <param name="State">目标设备运行状态。</param>
/// <param name="IsLoaded">目标载货标志。</param>
public sealed record SetConveyorStatePayload(DeviceState State, bool IsLoaded);

/// <summary>主动停止穿梭车充电报文。</summary>
public sealed record StopChargingPayload();
