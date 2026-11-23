using WcsDemo.Contracts.Devices;

namespace WcsDemo.Contracts.Protocol.Messages;

/// <summary>设备状态上报报文。</summary>
public sealed record StatusReportPayload(DeviceStatus Status);
