using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>设备世界：共享网格、提升机登记与轿厢载车绑定。</summary>
public sealed class SimulationWorld(GridMap grid)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ISimulatedDevice> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LiftSimulator> _lifts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ShuttleSimulator> _loaded = new(StringComparer.Ordinal);

    public GridMap Grid { get; } = grid;

    public void Register(ISimulatedDevice device)
    {
        lock (_gate)
        {
            _devices[device.DeviceId] = device;
            if (device is LiftSimulator lift)
                _lifts[lift.DeviceId] = lift;
        }
    }

    public LiftSimulator? FindLift(string hoistId)
    {
        lock (_gate)
            return _lifts.GetValueOrDefault(hoistId);
    }

    public ShuttleSimulator? FindLoadedShuttle(string hoistId)
    {
        lock (_gate)
            return _loaded.GetValueOrDefault(hoistId);
    }

    public void Bind(string hoistId, ShuttleSimulator shuttle)
    {
        lock (_gate)
            _loaded[hoistId] = shuttle;
    }

    public void Unbind(ShuttleSimulator shuttle)
    {
        lock (_gate)
        {
            var key = _loaded.FirstOrDefault(p => ReferenceEquals(p.Value, shuttle)).Key;
            if (key is not null)
                _loaded.Remove(key);
        }
    }

    /// <summary>提升机移动完成后同步轿厢内穿梭车的位置。</summary>
    public void UpdateLoadedShuttleLayer(string hoistId, int layer)
    {
        ShuttleSimulator? shuttle;
        LiftSimulator? lift;
        lock (_gate)
        {
            _loaded.TryGetValue(hoistId, out shuttle);
            _lifts.TryGetValue(hoistId, out lift);
        }

        if (shuttle is null || lift is null)
            return;

        shuttle.SetPositionFromHoist(
            new Position(lift.CurrentPosition.Row, lift.CurrentPosition.Column, layer));
    }
}
