using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.State;

/// <summary>单台设备在 WCS 内存中的实时运行状态。</summary>
public sealed record DeviceRuntimeState(
    string DeviceId,
    DeviceKind Kind,
    int Port,
    bool IsConnected,
    bool HasReported,
    DeviceRunState State,
    double? BatteryLevel,
    DeviceChargingState ChargingState,
    GridCoord? Position,
    bool IsLoaded,
    bool InHoist,
    string? HoistId,
    DateTimeOffset UpdatedAt);

/// <summary>线程安全的设备运行时状态存储，负责协议状态合并与脏快照批刷。</summary>
public sealed class DeviceStateStore
{
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, MutableDeviceState> _states = new(StringComparer.OrdinalIgnoreCase);

    public DeviceStateStore(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public void ResetForLayout(WcsGridTopology topology)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            _states.Clear();
            foreach (var device in topology.GetDevices())
            {
                _states[device.DeviceId] = new MutableDeviceState
                {
                    DeviceId = device.DeviceId,
                    Kind = device.Kind,
                    Port = device.Port,
                    IsConnected = false,
                    HasReported = false,
                    HasEverReported = false,
                    State = DeviceRunState.Offline,
                    BatteryLevel = device.InitialBattery,
                    ChargingState = DeviceChargingState.NotCharging,
                    Position = new GridCoord(device.Layer, device.Row, device.Column),
                    IsLoaded = false,
                    InHoist = false,
                    HoistId = null,
                    UpdatedAt = now,
                    // 仅曾实报过状态的设备及其后续断线事件标记为脏，避免未实报设备的初始占位覆盖持久化快照
                    IsDirty = false,
                };
            }
        }
    }

    public void MarkConnected(string deviceId)
    {
        lock (_gate)
        {
            if (_states.TryGetValue(deviceId, out var entry))
            {
                entry.IsConnected = true;
                entry.HasReported = false;
                entry.UpdatedAt = _timeProvider.GetUtcNow();
            }
        }
    }

    public DeviceRuntimeState? MarkDisconnected(string deviceId)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(deviceId, out var entry))
                return null;

            entry.IsConnected = false;
            entry.HasReported = false;
            entry.State = DeviceRunState.Offline;
            entry.UpdatedAt = _timeProvider.GetUtcNow();
            if (entry.HasEverReported)
                entry.IsDirty = true;
            return entry.ToSnapshot();
        }
    }

    public DeviceRuntimeState ApplyStatusReport(DeviceStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        lock (_gate)
        {
            if (!_states.TryGetValue(status.DeviceId, out var entry))
            {
                entry = new MutableDeviceState
                {
                    DeviceId = status.DeviceId,
                    Kind = MapDeviceKind(status.DeviceType),
                    Port = 0,
                };
                _states[status.DeviceId] = entry;
            }

            entry.Kind = MapDeviceKind(status.DeviceType);
            entry.IsConnected = true;
            entry.HasReported = true;
            entry.HasEverReported = true;
            entry.State = MapRunState(status.State);
            entry.BatteryLevel = status.BatteryLevel;
            entry.ChargingState = MapChargingState(status.ChargingState);
            entry.Position = status.Position is null
                ? entry.Position
                : new GridCoord(status.Position.Layer, status.Position.Row, status.Position.Column);
            entry.IsLoaded = status.IsLoaded;
            entry.InHoist = status.InHoist;
            entry.HoistId = status.InHoist ? status.HoistId : null;
            entry.UpdatedAt = _timeProvider.GetUtcNow();
            entry.IsDirty = true;
            return entry.ToSnapshot();
        }
    }

    public DeviceRuntimeState? TryGet(string deviceId)
    {
        lock (_gate)
            return _states.TryGetValue(deviceId, out var entry) ? entry.ToSnapshot() : null;
    }

    public IReadOnlyList<DeviceRuntimeState> ListAll()
    {
        lock (_gate)
            return _states.Values
                .OrderBy(s => s.DeviceId, StringComparer.OrdinalIgnoreCase)
                .Select(s => s.ToSnapshot())
                .ToArray();
    }

    public bool AreAllConnectedDevicesReported()
    {
        lock (_gate)
        {
            var connected = _states.Values.Where(s => s.IsConnected).ToList();
            return connected.Count > 0 && connected.All(s => s.HasReported);
        }
    }

    public IReadOnlyList<DeviceRuntimeState> DrainDirtySnapshots()
    {
        lock (_gate)
        {
            var list = new List<DeviceRuntimeState>();
            foreach (var entry in _states.Values)
            {
                if (!entry.IsDirty)
                    continue;
                entry.IsDirty = false;
                list.Add(entry.ToSnapshot());
            }
            return list;
        }
    }

    /// <summary>返回全部曾实报过状态的设备快照并清除脏标记，避免停机全量刷库时用未实报占位覆盖持久化快照。</summary>
    public IReadOnlyList<DeviceRuntimeState> TakeEverReportedSnapshots()
    {
        lock (_gate)
        {
            var list = new List<DeviceRuntimeState>();
            foreach (var entry in _states.Values.OrderBy(s => s.DeviceId, StringComparer.OrdinalIgnoreCase))
            {
                if (!entry.HasEverReported)
                    continue;
                entry.IsDirty = false;
                list.Add(entry.ToSnapshot());
            }
            return list;
        }
    }

    public static DeviceKind MapDeviceKind(DeviceType deviceType) => deviceType switch
    {
        DeviceType.Shuttle => DeviceKind.Shuttle,
        DeviceType.Conveyor => DeviceKind.Conveyor,
        DeviceType.Lift => DeviceKind.Lift,
        _ => throw new ArgumentOutOfRangeException(nameof(deviceType), deviceType, null),
    };

    public static DeviceRunState MapRunState(DeviceState state) => state switch
    {
        DeviceState.Offline => DeviceRunState.Offline,
        DeviceState.Idle => DeviceRunState.Idle,
        DeviceState.Busy => DeviceRunState.Busy,
        DeviceState.Charging => DeviceRunState.Charging,
        DeviceState.Fault => DeviceRunState.Fault,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    public static DeviceChargingState MapChargingState(ChargingState state) => state switch
    {
        ChargingState.NotCharging => DeviceChargingState.NotCharging,
        ChargingState.Charging => DeviceChargingState.Charging,
        ChargingState.FullyCharged => DeviceChargingState.FullyCharged,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    private sealed class MutableDeviceState
    {
        public string DeviceId { get; set; } = string.Empty;
        public DeviceKind Kind { get; set; }
        public int Port { get; set; }
        public bool IsConnected { get; set; }
        public bool HasReported { get; set; }
        public bool HasEverReported { get; set; }
        public DeviceRunState State { get; set; }
        public double? BatteryLevel { get; set; }
        public DeviceChargingState ChargingState { get; set; }
        public GridCoord? Position { get; set; }
        public bool IsLoaded { get; set; }
        public bool InHoist { get; set; }
        public string? HoistId { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public bool IsDirty { get; set; }

        public DeviceRuntimeState ToSnapshot() => new(
            DeviceId,
            Kind,
            Port,
            IsConnected,
            HasReported,
            State,
            BatteryLevel,
            ChargingState,
            Position,
            IsLoaded,
            InHoist,
            HoistId,
            UpdatedAt);
    }
}
