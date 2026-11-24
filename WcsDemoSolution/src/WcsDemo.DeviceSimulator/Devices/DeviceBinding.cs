namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>设备实例与其 TCP 端口的绑定。</summary>
public sealed record DeviceBinding(ISimulatedDevice Device, int Port);
