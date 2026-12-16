using WcsDemo.Contracts.Devices;

namespace WcsDemo.Contracts.Protocol.Messages;

/// <summary>设备状态上报报文。</summary>
/// <param name="Status">设备最新状态快照。</param>
public sealed record StatusReportPayload(DeviceStatus Status);
