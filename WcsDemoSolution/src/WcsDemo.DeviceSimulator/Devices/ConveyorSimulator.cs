using System.Text.Json;
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Persistence;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>输送线：命令 Transfer，支持载货状态生命周期与穿梭车交接。</summary>
public sealed class ConveyorSimulator : SimulatedDeviceBase
{
    private readonly SimulationWorld? _world;
    private readonly object _cargoGate = new();
    private bool _isLoaded;
    private bool? _pendingLoadState;
    private bool _dirtyStatus;

    /// <summary>初始化输送线仿真实例。</summary>
    public ConveyorSimulator(
        DeviceSpec spec,
        SimulationParameters parameters,
        FaultInjector faultInjector,
        SimulationWorld? world = null)
        : base(spec, parameters, faultInjector)
    {
        _world = world;
    }

    /// <summary>当前输送线平台是否载有货物。</summary>
    public bool IsLoaded
    {
        get
        {
            lock (_cargoGate)
                return _isLoaded;
        }
    }

    /// <summary>校验并规划 <c>Transfer</c> 输送指令，区分入库（to &gt; from）与出库（to &lt; from）互锁条件。</summary>
    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        if (!string.Equals(command, DeviceCommands.Transfer, StringComparison.OrdinalIgnoreCase))
            return null;

        var from = args.GetProperty("from").GetInt32();
        var to = args.GetProperty("to").GetInt32();
        if (from < 1 || to < 1)
            throw new CommandRejectedException("INVALID_SEGMENT", $"输送线段号必须大于 0：from={from}, to={to}");

        var isInbound = to > from;
        var isOutbound = to < from;
        if (_world is not null)
        {
            var loaded = IsLoaded;
            if (isInbound && loaded)
                throw new CommandRejectedException("CONVEYOR_OCCUPIED", "输送线已有货物，不能重复入库输送");
            // 仅入库方向拦截停在输送线格上的“载货且非轿厢内”穿梭车以防撞货；
            // 空载穿梭车（准备接货）与出库方向（货物从巷道侧送出）不受此限制
            if (isInbound && _world.FindLoadedShuttleAt(CurrentPosition) is { } blockingShuttle)
                throw new CommandRejectedException(
                    "CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE",
                    $"输送线格上有载货穿梭车 {blockingShuttle.DeviceId} 停留，禁止执行入库输送");
            if (isOutbound && !loaded)
                throw new CommandRejectedException("CONVEYOR_EMPTY", "输送线无货，不能执行出库输送");
        }

        _pendingLoadState = isInbound ? true : isOutbound ? false : null;
        var segments = Math.Abs(to - from);

        return new DeviceCommandPlan(
            command,
            TimeSpan.FromSeconds(segments * Parameters.ConveyorSecondsPerSegment),
            0,
            null);
    }

    protected override void OnCommandFinished(List<DeviceEvent> events, bool succeeded)
    {
        if (_pendingLoadState is bool targetLoaded)
        {
            if (succeeded)
            {
                lock (_cargoGate)
                    _isLoaded = targetLoaded;
            }
            _pendingLoadState = null;
        }
    }

    /// <summary>手动覆写输送线平台状态与载货标志，仅允许 Idle 或 Fault，清空进行中步骤。</summary>
    public void SetPlatformState(DeviceState state, bool isLoaded)
    {
        if (state is not (DeviceState.Idle or DeviceState.Fault))
            throw new ArgumentOutOfRangeException(nameof(state), state, "输送线手动设置状态仅允许 Idle 或 Fault");

        ExecuteLocked(() =>
        {
            ClearActiveCommandCore();
            State = state;
            _pendingLoadState = null;
            ResetStatusReportTimerCore();
            lock (_cargoGate)
            {
                _isLoaded = isLoaded;
                _dirtyStatus = false;
            }
        });
    }

    protected override void OnResetToDefault()
    {
        _pendingLoadState = null;
        lock (_cargoGate)
        {
            _isLoaded = false;
            _dirtyStatus = false;
        }
    }

    /// <summary>穿梭车在输送线格完成取货/放货后同步载货状态，并在下一次 Tick 推送状态变更。</summary>
    internal void SetLoadedFromShuttle(bool loaded)
    {
        lock (_cargoGate)
        {
            _isLoaded = loaded;
            _dirtyStatus = true;
        }
    }

    /// <inheritdoc />
    protected override void OnTick(TimeSpan delta, List<DeviceEvent> events)
    {
        // 通过 _dirtyStatus 在输送线自身 Tick 内上报，使穿梭车交接产生的状态报告从输送线所属端口发出
        var shouldReport = false;
        lock (_cargoGate)
        {
            if (_dirtyStatus)
            {
                _dirtyStatus = false;
                shouldReport = true;
            }
        }

        if (shouldReport)
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
    }

    /// <inheritdoc />
    protected override DeviceStatus SnapshotCore() =>
        new(DeviceId, DeviceType, State, CurrentPosition, IsLoaded: IsLoaded);

    /// <summary>从持久化快照恢复输送线状态与载货状态（固定坐标保持布局初始位置，Busy 规范化为 Idle）。</summary>
    internal void RestoreRuntimeState(DeviceRuntimeSnapshot snapshot, ILogger? logger = null)
    {
        ExecuteLocked(() =>
        {
            var state = snapshot.State == DeviceState.Fault ? DeviceState.Fault : DeviceState.Idle;
            RestoreBaseStateCore(state, InitialPosition);
            _pendingLoadState = null;
            lock (_cargoGate)
            {
                _isLoaded = snapshot.IsLoaded;
                _dirtyStatus = false;
            }
        });
    }

    /// <inheritdoc />
    protected override DeviceRuntimeSnapshot CaptureRuntimeStateCore() =>
        new(DeviceId, DeviceType, NormalizePersistedState(State), CurrentPosition, IsLoaded: IsLoaded);
}
