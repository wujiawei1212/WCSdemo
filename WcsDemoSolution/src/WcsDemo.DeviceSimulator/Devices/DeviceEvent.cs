using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>设备仿真产生的事件，由宿主翻译为协议消息。</summary>
public abstract record DeviceEvent(string DeviceId);

/// <summary>任务完成。</summary>
public sealed record TaskCompletedEvent(string DeviceId, string StepId) : DeviceEvent(DeviceId);

/// <summary>任务失败。</summary>
public sealed record TaskFailedEvent(
    string DeviceId,
    string StepId,
    string ErrorCode,
    string Message) : DeviceEvent(DeviceId);

/// <summary>设备状态变化，需要上报 StatusReport。</summary>
public sealed record DeviceStatusChangedEvent(DeviceStatus Status) : DeviceEvent(Status.DeviceId);
