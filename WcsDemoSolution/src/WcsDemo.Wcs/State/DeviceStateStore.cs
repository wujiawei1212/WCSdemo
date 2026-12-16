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

/// <summary>
/// 线程安全的设备运行时状态存储，负责协议状态合并与脏快照批刷。
/// </summary>
/// <remarks>
/// 内存快照与数据库异步落盘分离：调度循环与 API 查询直接基于内存快照运行，
/// 通过 <see cref="DrainDirtySnapshots"/> 与 <see cref="TakeEverReportedSnapshots"/> 异步批量持久化，
/// 避免高频设备上报直接冲击数据库事务。
/// </remarks>
public sealed class DeviceStateStore
{
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, MutableDeviceState> _states = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>初始化设备运行时状态存储。</summary>
    public DeviceStateStore(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>按新激活的仓库拓扑重置内存设备台账（初始仅登记占位，未实报前不标脏）。</summary>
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

    /// <summary>标记设备 TCP 已建连，并重置本轮会话实报标志以等待最新状态上报。</summary>
    public void MarkConnected(string deviceId)
    {
        lock (_gate)
        {
            if (_states.TryGetValue(deviceId, out var entry))
            {
                entry.IsConnected = true;
                // 重连后要求重新收到一次 StatusReport 再参与调度，防止使用断线前陈旧坐标或载货态
                entry.HasReported = false;
                entry.UpdatedAt = _timeProvider.GetUtcNow();
            }
        }
    }

    /// <summary>标记设备离线断连；仅曾实报过状态的设备才触发持久化脏标记。</summary>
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
            // 未实报过的初始占位不标脏，避免把未连通设备的默认离线态覆盖进库内历史快照
            if (entry.HasEverReported)
                entry.IsDirty = true;
            return entry.ToSnapshot();
        }
    }

    /// <summary>合并设备上报的实时协议状态并标记为待落盘脏快照。</summary>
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
            // 不在轿厢内时显式清空 HoistId，避免下游依据残留 HoistId 误判占梯
            entry.HoistId = status.InHoist ? status.HoistId : null;
            entry.UpdatedAt = _timeProvider.GetUtcNow();
            entry.IsDirty = true;
            return entry.ToSnapshot();
        }
    }

    /// <summary>人工复位单台设备为当前布局默认状态并标记脏快照。</summary>
    public DeviceRuntimeState ResetDeviceToDefault(DeviceInstance device, DeviceRunState? overrideState = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (!_states.TryGetValue(device.DeviceId, out var entry))
            {
                entry = new MutableDeviceState
                {
                    DeviceId = device.DeviceId,
                    Kind = device.Kind,
                    Port = device.Port,
                    IsConnected = false,
                };
                _states[device.DeviceId] = entry;
            }

            entry.Kind = device.Kind;
            entry.Port = device.Port;
            entry.HasEverReported = true;
            if (entry.IsConnected)
                entry.HasReported = true;
            entry.State = overrideState ?? (entry.IsConnected ? DeviceRunState.Idle : DeviceRunState.Offline);
            entry.BatteryLevel = device.InitialBattery;
            entry.ChargingState = DeviceChargingState.NotCharging;
            entry.Position = new GridCoord(device.Layer, device.Row, device.Column);
            entry.IsLoaded = false;
            entry.InHoist = false;
            entry.HoistId = null;
            entry.UpdatedAt = now;
            entry.IsDirty = true;
            return entry.ToSnapshot();
        }
    }

    /// <summary>提升机复位时清理所有绑定在该轿厢内的穿梭车 InHoist 状态。</summary>
    public IReadOnlyList<DeviceRuntimeState> ClearShuttleHoistBindings(string hoistId)
    {
        if (string.IsNullOrWhiteSpace(hoistId))
            return [];

        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            var affected = new List<DeviceRuntimeState>();
            foreach (var entry in _states.Values)
            {
                if (entry.Kind == DeviceKind.Shuttle
                    && entry.InHoist
                    && string.Equals(entry.HoistId, hoistId, StringComparison.OrdinalIgnoreCase))
                {
                    entry.InHoist = false;
                    entry.HoistId = null;
                    if (entry.IsConnected)
                    {
                        // 已连接穿梭车将由模拟器异步 ForceDetachFromHoist 上报梯外真实坐标；
                        // 暂置 HasReported=false，防止在实报到达前立即被派发新任务
                        entry.HasReported = false;
                    }
                    entry.HasEverReported = true;
                    entry.UpdatedAt = now;
                    entry.IsDirty = true;
                    affected.Add(entry.ToSnapshot());
                }
            }
            return affected;
        }
    }

    /// <summary>人工覆盖输送线运行状态与载货标志并标记脏快照。</summary>
    public DeviceRuntimeState? ApplyConveyorManualState(
        string deviceId,
        DeviceRunState state,
        bool isLoaded,
        DeviceInstance? fallbackDefinition = null)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_states.TryGetValue(deviceId, out var entry))
            {
                if (fallbackDefinition is null)
                    return null;

                entry = new MutableDeviceState
                {
                    DeviceId = fallbackDefinition.DeviceId,
                    Kind = fallbackDefinition.Kind,
                    Port = fallbackDefinition.Port,
                    IsConnected = false,
                    Position = new GridCoord(fallbackDefinition.Layer, fallbackDefinition.Row, fallbackDefinition.Column),
                };
                _states[fallbackDefinition.DeviceId] = entry;
            }

            entry.State = state;
            entry.IsLoaded = isLoaded;
            entry.HasEverReported = true;
            if (entry.IsConnected)
                entry.HasReported = true;
            entry.UpdatedAt = now;
            entry.IsDirty = true;
            return entry.ToSnapshot();
        }
    }

    /// <summary>按设备编号查询当前实时状态快照（不存在返回 null）。</summary>
    public DeviceRuntimeState? TryGet(string deviceId)
    {
        lock (_gate)
            return _states.TryGetValue(deviceId, out var entry) ? entry.ToSnapshot() : null;
    }

    /// <summary>返回按设备编号排序的全部设备实时状态快照。</summary>
    public IReadOnlyList<DeviceRuntimeState> ListAll()
    {
        lock (_gate)
            return _states.Values
                .OrderBy(s => s.DeviceId, StringComparer.OrdinalIgnoreCase)
                .Select(s => s.ToSnapshot())
                .ToArray();
    }

    /// <summary>判断是否至少存在一台已连接设备且所有已连接设备均已完成首包状态上报。</summary>
    public bool AreAllConnectedDevicesReported()
    {
        lock (_gate)
        {
            var connected = _states.Values.Where(s => s.IsConnected).ToList();
            return connected.Count > 0 && connected.All(s => s.HasReported);
        }
    }

    /// <summary>提取并清除所有已标脏设备快照，供后台定时异步落盘使用。</summary>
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

    /// <summary>将协议设备类型映射为领域层设备类型。</summary>
    public static DeviceKind MapDeviceKind(DeviceType deviceType) => deviceType switch
    {
        DeviceType.Shuttle => DeviceKind.Shuttle,
        DeviceType.Conveyor => DeviceKind.Conveyor,
        DeviceType.Lift => DeviceKind.Lift,
        _ => throw new ArgumentOutOfRangeException(nameof(deviceType), deviceType, null),
    };

    /// <summary>将协议运行状态映射为领域层运行状态。</summary>
    public static DeviceRunState MapRunState(DeviceState state) => state switch
    {
        DeviceState.Offline => DeviceRunState.Offline,
        DeviceState.Idle => DeviceRunState.Idle,
        DeviceState.Busy => DeviceRunState.Busy,
        DeviceState.Charging => DeviceRunState.Charging,
        DeviceState.Fault => DeviceRunState.Fault,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    /// <summary>将协议充电状态映射为领域层充电状态。</summary>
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
