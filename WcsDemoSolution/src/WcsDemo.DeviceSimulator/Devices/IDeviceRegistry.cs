namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>当前生效的设备集合，支持布局热重载时整体替换。</summary>
public interface IDeviceRegistry
{
    /// <summary>当前注册表中的全部模拟设备快照列表。</summary>
    IReadOnlyCollection<ISimulatedDevice> All { get; }

    /// <summary>去重并升序排列的全部监听端口。</summary>
    IReadOnlyCollection<int> Ports { get; }

    /// <summary>按设备编号查找模拟设备；不存在返回 <c>null</c>。</summary>
    ISimulatedDevice? Find(string deviceId);

    /// <summary>按设备编号查找设备及端口绑定信息；不存在返回 <c>null</c>。</summary>
    DeviceBinding? FindBinding(string deviceId);

    /// <summary>查询绑定到指定监听端口的设备列表。</summary>
    IReadOnlyList<ISimulatedDevice> FindByPort(int port);

    /// <summary>原子替换整套设备绑定集合（布局初始化或热重载时调用）。</summary>
    void Replace(IReadOnlyDictionary<string, DeviceBinding> bindings);
}
