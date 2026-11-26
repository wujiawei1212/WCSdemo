namespace WcsDemo.DeviceSimulator.Devices;

/// <inheritdoc />
public sealed class DeviceRegistry : IDeviceRegistry
{
    private readonly object _gate = new();
    private IReadOnlyDictionary<string, DeviceBinding> _bindings =
        new Dictionary<string, DeviceBinding>(StringComparer.Ordinal);

    public IReadOnlyCollection<ISimulatedDevice> All
    {
        get
        {
            lock (_gate)
                return _bindings.Values.Select(b => b.Device).ToArray();
        }
    }

    public IReadOnlyCollection<int> Ports
    {
        get
        {
            lock (_gate)
                return _bindings.Values.Select(b => b.Port).Distinct().OrderBy(p => p).ToArray();
        }
    }

    public ISimulatedDevice? Find(string deviceId)
    {
        lock (_gate)
            return _bindings.TryGetValue(deviceId, out var binding) ? binding.Device : null;
    }

    public DeviceBinding? FindBinding(string deviceId)
    {
        lock (_gate)
            return _bindings.TryGetValue(deviceId, out var binding) ? binding : null;
    }

    public IReadOnlyList<ISimulatedDevice> FindByPort(int port)
    {
        lock (_gate)
            return _bindings.Values.Where(b => b.Port == port).Select(b => b.Device).ToArray();
    }

    public void Replace(IReadOnlyDictionary<string, DeviceBinding> bindings)
    {
        lock (_gate)
            _bindings = new Dictionary<string, DeviceBinding>(bindings, StringComparer.Ordinal);
    }
}
