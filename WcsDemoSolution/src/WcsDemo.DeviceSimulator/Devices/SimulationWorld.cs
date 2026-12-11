using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>设备世界：共享网格、提升机与输送线登记及轿厢载车绑定。</summary>
public sealed class SimulationWorld(GridMap grid)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, LiftSimulator> _lifts = new(StringComparer.Ordinal);
    private readonly Dictionary<Position, ConveyorSimulator> _conveyorsByPosition = new();
    private readonly Dictionary<string, ShuttleSimulator> _shuttles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ShuttleSimulator> _loaded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ShuttleSimulator> _reserved = new(StringComparer.Ordinal);

    public GridMap Grid { get; } = grid;

    public void Register(ISimulatedDevice device)
    {
        lock (_gate)
        {
            switch (device)
            {
                case LiftSimulator lift:
                    _lifts[lift.DeviceId] = lift;
                    break;
                case ConveyorSimulator conveyor:
                    _conveyorsByPosition[conveyor.CurrentPosition] = conveyor;
                    break;
                case ShuttleSimulator shuttle:
                    _shuttles[shuttle.DeviceId] = shuttle;
                    break;
            }
        }
    }

    public LiftSimulator? FindLift(string hoistId)
    {
        lock (_gate)
            return _lifts.GetValueOrDefault(hoistId);
    }

    public LiftSimulator? FindLiftAt(int row, int column)
    {
        lock (_gate)
            return _lifts.Values.FirstOrDefault(
                l => l.CurrentPosition.Row == row && l.CurrentPosition.Column == column);
    }

    public ConveyorSimulator? FindConveyorAt(Position position)
    {
        lock (_gate)
            return _conveyorsByPosition.GetValueOrDefault(position);
    }

    /// <summary>查询是否存在载货且非轿厢内的穿梭车停留在指定坐标（先释放世界锁再采样，避免锁序反转）。</summary>
    public ShuttleSimulator? FindLoadedShuttleAt(Position position)
    {
        ShuttleSimulator[] shuttles;
        lock (_gate)
            shuttles = _shuttles.Values.ToArray();

        foreach (var shuttle in shuttles)
        {
            var status = shuttle.Snapshot();
            if (status.IsLoaded && !status.InHoist && status.Position == position)
                return shuttle;
        }

        return null;
    }

    public ShuttleSimulator? FindLoadedShuttle(string hoistId)
    {
        lock (_gate)
            return _loaded.GetValueOrDefault(hoistId);
    }

    public bool IsReserved(string hoistId)
    {
        lock (_gate)
            return _reserved.ContainsKey(hoistId);
    }

    /// <summary>进入中预留轿厢：已被绑定或被其他车预留时失败（同车重复预视为成功）。</summary>
    public bool TryReserve(string hoistId, ShuttleSimulator shuttle)
    {
        lock (_gate)
        {
            if (_loaded.ContainsKey(hoistId))
                return false;

            if (_reserved.TryGetValue(hoistId, out var existing))
                return ReferenceEquals(existing, shuttle);

            _reserved[hoistId] = shuttle;
            return true;
        }
    }

    /// <summary>释放某车的进入中预留（进入失败时调用）。</summary>
    public void Release(ShuttleSimulator shuttle)
    {
        lock (_gate)
        {
            var key = _reserved.FirstOrDefault(p => ReferenceEquals(p.Value, shuttle)).Key;
            if (key is not null)
                _reserved.Remove(key);
        }
    }

    public void Bind(string hoistId, ShuttleSimulator shuttle)
    {
        lock (_gate)
        {
            _loaded[hoistId] = shuttle;
            _reserved.Remove(hoistId);
        }
    }

    public void Unbind(ShuttleSimulator shuttle)
    {
        lock (_gate)
        {
            var loadedKey = _loaded.FirstOrDefault(p => ReferenceEquals(p.Value, shuttle)).Key;
            if (loadedKey is not null)
                _loaded.Remove(loadedKey);

            var reservedKey = _reserved.FirstOrDefault(p => ReferenceEquals(p.Value, shuttle)).Key;
            if (reservedKey is not null)
                _reserved.Remove(reservedKey);
        }
    }

    /// <summary>按提升机编号解绑载车与预留状态，并安全分离原轿厢内穿梭车。</summary>
    public void UnbindByHoist(string hoistId)
    {
        ShuttleSimulator? loadedShuttle;
        ShuttleSimulator? reservedShuttle;
        lock (_gate)
        {
            _loaded.Remove(hoistId, out loadedShuttle);
            _reserved.Remove(hoistId, out reservedShuttle);
        }

        loadedShuttle?.ForceDetachFromHoist();
        if (reservedShuttle is not null && !ReferenceEquals(reservedShuttle, loadedShuttle))
            reservedShuttle.ForceDetachFromHoist();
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
