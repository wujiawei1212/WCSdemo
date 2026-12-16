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

    /// <summary>当前布局展开后的运行时网格图。</summary>
    public GridMap Grid { get; } = grid;

    /// <summary>将设备登记到仿真世界索引中，供跨设备互锁与状态联动查询。</summary>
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

    /// <summary>按提升机编号查找提升机实例。</summary>
    public LiftSimulator? FindLift(string hoistId)
    {
        lock (_gate)
            return _lifts.GetValueOrDefault(hoistId);
    }

    /// <summary>按井道行列坐标查找提升机实例。</summary>
    public LiftSimulator? FindLiftAt(int row, int column)
    {
        lock (_gate)
            return _lifts.Values.FirstOrDefault(
                l => l.CurrentPosition.Row == row && l.CurrentPosition.Column == column);
    }

    /// <summary>按坐标查找绑定的输送线实例。</summary>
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

    /// <summary>查询当前绑定在指定提升机轿厢内的穿梭车。</summary>
    public ShuttleSimulator? FindLoadedShuttle(string hoistId)
    {
        lock (_gate)
            return _loaded.GetValueOrDefault(hoistId);
    }

    /// <summary>判断指定提升机是否已被穿梭车预留（正在执行 EnterHoist）。</summary>
    public bool IsReserved(string hoistId)
    {
        lock (_gate)
            return _reserved.ContainsKey(hoistId);
    }

    /// <summary>进入中预留轿厢：已被绑定或被其他车预留时失败（同车重复预留视为成功）。</summary>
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

    /// <summary>将穿梭车正式绑定到提升机轿厢，并清除进入中预留。</summary>
    public void Bind(string hoistId, ShuttleSimulator shuttle)
    {
        lock (_gate)
        {
            _loaded[hoistId] = shuttle;
            _reserved.Remove(hoistId);
        }
    }

    /// <summary>解除指定穿梭车在任意提升机上的载车绑定与预留。</summary>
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

        // 在世界锁外调用 ForceDetachFromHoist，避免与 ShuttleSimulator 内部锁交叉产生死锁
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

        // 同样在释放 _gate 后再更新穿梭车坐标，保持统一的“无嵌套锁”约定
        shuttle.SetPositionFromHoist(
            new Position(lift.CurrentPosition.Row, lift.CurrentPosition.Column, layer));
    }
}
