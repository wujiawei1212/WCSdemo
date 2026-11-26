namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>当前生效的设备集合，支持布局热重载时整体替换。</summary>
public interface IDeviceRegistry
{
    IReadOnlyCollection<ISimulatedDevice> All { get; }

    IReadOnlyCollection<int> Ports { get; }

    ISimulatedDevice? Find(string deviceId);

    DeviceBinding? FindBinding(string deviceId);

    IReadOnlyList<ISimulatedDevice> FindByPort(int port);

    void Replace(IReadOnlyDictionary<string, DeviceBinding> bindings);
}
