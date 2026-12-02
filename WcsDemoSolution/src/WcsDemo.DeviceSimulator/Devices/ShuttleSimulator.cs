using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>四向穿梭车：同层网格移动，命令 MoveTo/Fetch/Store/EnterHoist/ExitHoist。</summary>
public sealed class ShuttleSimulator : SimulatedDeviceBase
{
    private readonly GridMap _grid;
    private readonly SimulationWorld? _world;
    private readonly double _initialBattery;
    private TimeSpan _sinceStatusReport;
    private bool? _pendingLoadState;
    private string? _pendingHoistId;
    private bool _dirtyStatus;

    public ShuttleSimulator(
        DeviceSpec spec,
        GridMap grid,
        SimulationParameters parameters,
        FaultInjector faultInjector,
        SimulationWorld? world = null)
        : base(spec, parameters, faultInjector)
    {
        _grid = grid;
        _world = world;
        _initialBattery = Math.Clamp(spec.InitialBattery, 0, 100);
        BatteryLevel = _initialBattery;
    }

    public double BatteryLevel { get; private set; }

    public ChargingState ChargingState { get; private set; } = ChargingState.NotCharging;

    public bool IsLoaded { get; private set; }

    public bool InHoist { get; private set; }

    public string? HoistId { get; private set; }

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        if (InHoist && !IsCommand(command, DeviceCommands.ExitHoist))
            throw new CommandRejectedException("IN_HOIST", "穿梭车在提升机内，只能执行 ExitHoist");

        if (IsCommand(command, DeviceCommands.EnterHoist))
            return PlanEnterHoist(args);
        if (IsCommand(command, DeviceCommands.ExitHoist))
            return PlanExitHoist(args);

        var isMove = IsCommand(command, DeviceCommands.MoveTo);
        var isFetch = IsCommand(command, DeviceCommands.Fetch);
        var isStore = IsCommand(command, DeviceCommands.Store);
        if (!isMove && !isFetch && !isStore)
            return null;

        if (isFetch && IsLoaded)
            throw new CommandRejectedException("ALREADY_LOADED", "穿梭车已载货，不能重复取货");
        if (isStore && !IsLoaded)
            throw new CommandRejectedException("NOT_LOADED", "穿梭车未载货，不能执行放货");

        var targetRow = args.TryGetProperty("row", out var rowElement)
            ? rowElement.GetInt32()
            : CurrentPosition.Row;
        var targetColumn = args.GetProperty("column").GetInt32();
        if (args.TryGetProperty("layer", out var layerElement)
            && layerElement.GetInt32() != CurrentPosition.Layer)
            throw new CommandRejectedException("LAYER_MISMATCH", "穿梭车移动目标必须在同一层，跨层请乘提升机");

        var target = new Position(targetRow, targetColumn, CurrentPosition.Layer);
        var path = _grid.FindPath(
            CurrentPosition,
            target,
            p => _grid.IsHoistAccess(p.Layer, p.Row, p.Column));
        if (path is null)
        {
            var rawPath = _grid.FindPath(CurrentPosition, target);
            if (rawPath is not null
                && rawPath.Skip(1).Any(p => _grid.IsHoistAccess(p.Layer, p.Row, p.Column)))
                throw new CommandRejectedException(
                    "HOIST_ACCESS_FORBIDDEN",
                    "普通移动不可进入提升机格，请通过 EnterHoist 进梯");

            throw new CommandRejectedException("UNREACHABLE", "目标格不可达");
        }

        if (isFetch || isStore)
        {
            var conveyor = _world?.FindConveyorAt(target);
            if (conveyor is not null)
            {
                if (isFetch && !conveyor.IsLoaded)
                    throw new CommandRejectedException("CONVEYOR_EMPTY", "输送线无货，穿梭车不能取货");
                if (isStore && conveyor.IsLoaded)
                    throw new CommandRejectedException("CONVEYOR_OCCUPIED", "输送线已有货物，穿梭车不能放货");
            }
        }

        var cells = path.Count - 1;

        var seconds = cells * Parameters.TravelSecondsPerCell;
        var drain = cells * Parameters.BatteryDrainPerCell;
        if (isFetch || isStore)
        {
            seconds += Parameters.ForkSecondsPerOperation;
            drain += Parameters.ForkBatteryDrain;
        }

        _pendingLoadState = isFetch ? true : isStore ? false : null;
        return new DeviceCommandPlan(command, TimeSpan.FromSeconds(seconds), drain, target);
    }

    private DeviceCommandPlan PlanEnterHoist(JsonElement args)
    {
        var hoistId = args.GetProperty("hoistId").GetString()
            ?? throw new InvalidOperationException("hoistId 不能为空");
        var lift = _world?.FindLift(hoistId)
            ?? throw new CommandRejectedException("UNKNOWN_HOIST", $"提升机不存在：{hoistId}");
        if (lift.State != DeviceState.Idle)
            throw new CommandRejectedException("HOIST_BUSY", "提升机忙");
        if (lift.CurrentPosition.Layer != CurrentPosition.Layer)
            throw new CommandRejectedException("LIFT_NOT_AT_LAYER", "提升机不在当前层，禁止进梯");
        if (lift.HasCargo)
            throw new CommandRejectedException("HOIST_HAS_CARGO", "提升机当前载货，禁止穿梭车进梯");
        if (_world!.FindLoadedShuttle(hoistId) is not null)
            throw new CommandRejectedException("HOIST_BUSY", "提升机忙");
        if (_grid.IsHoistAccess(CurrentPosition.Layer, CurrentPosition.Row, CurrentPosition.Column)
            || !_grid.CanMove(CurrentPosition, lift.CurrentPosition))
            throw new CommandRejectedException("NOT_ADJACENT_TO_HOIST", "穿梭车必须位于提升机相邻联通的非井道格才能进梯");
        if (!_world!.TryReserve(hoistId, this))
            throw new CommandRejectedException("HOIST_BUSY", "提升机忙");

        _pendingHoistId = hoistId;
        return new DeviceCommandPlan(
            DeviceCommands.EnterHoist,
            TimeSpan.FromSeconds(Parameters.TravelSecondsPerCell),
            Parameters.BatteryDrainPerCell,
            lift.CurrentPosition);
    }

    private DeviceCommandPlan PlanExitHoist(JsonElement args)
    {
        if (!InHoist || HoistId is null)
            throw new CommandRejectedException("NOT_IN_HOIST", "穿梭车不在提升机内");

        var lift = _world?.FindLift(HoistId);
        if (lift is not null && lift.State != DeviceState.Idle)
            throw new CommandRejectedException("HOIST_BUSY", "提升机非空闲状态，不能驶出轿厢");

        var targetRow = args.GetProperty("row").GetInt32();
        var targetColumn = args.GetProperty("column").GetInt32();
        var target = new Position(targetRow, targetColumn, CurrentPosition.Layer);
        if (!_grid.Contains(target.Layer, target.Row, target.Column)
            || _grid.IsHoistAccess(target.Layer, target.Row, target.Column)
            || !_grid.CanMove(CurrentPosition, target))
            throw new CommandRejectedException("INVALID_EXIT_TARGET", "出梯目标必须为同层相邻联通的非井道格");

        return new DeviceCommandPlan(
            DeviceCommands.ExitHoist,
            TimeSpan.FromSeconds(Parameters.TravelSecondsPerCell),
            Parameters.BatteryDrainPerCell,
            target);
    }

    protected override void OnCommandStarted() =>
        ChargingState = ChargingState.NotCharging;

    protected override void OnCommandFinished(List<DeviceEvent> events, bool succeeded)
    {
        if (_pendingLoadState is bool loaded)
        {
            if (succeeded)
            {
                IsLoaded = loaded;
                var conveyor = _world?.FindConveyorAt(CurrentPosition);
                if (conveyor is not null)
                    conveyor.SetLoadedFromShuttle(!loaded);
            }
            _pendingLoadState = null;
        }

        if (string.Equals(LastCommand, DeviceCommands.EnterHoist, StringComparison.OrdinalIgnoreCase)
            && _pendingHoistId is not null)
        {
            var hoistId = _pendingHoistId;
            _pendingHoistId = null;
            if (succeeded)
            {
                HoistId = hoistId;
                InHoist = true;
                _world?.Bind(hoistId, this);
            }
            else
            {
                // 进入失败：释放进入中预留，避免提升机被永久占用
                _world?.Release(this);
            }
        }
        else if (succeeded
                 && string.Equals(LastCommand, DeviceCommands.ExitHoist, StringComparison.OrdinalIgnoreCase))
        {
            if (HoistId is not null)
                _world?.Unbind(this);
            InHoist = false;
            HoistId = null;
        }
    }

    protected override void ApplyBatteryCost(double cost) =>
        BatteryLevel = BatteryModel.Drain(BatteryLevel, cost);

    protected override void OnTick(TimeSpan delta, List<DeviceEvent> events)
    {
        var dirty = _dirtyStatus;
        _dirtyStatus = false;
        var initialCount = events.Count;

        if (!InHoist && State is not (DeviceState.Busy or DeviceState.Fault))
            TickCharging(delta, events);

        if (dirty && events.Count == initialCount)
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
    }

    private void TickCharging(TimeSpan delta, List<DeviceEvent> events)
    {
        var atStation = _grid.ChargingStations.Any(s =>
            s.Layer == CurrentPosition.Layer
            && s.Row == CurrentPosition.Row
            && s.Column == CurrentPosition.Column);

        if (!atStation)
        {
            if (ChargingState != ChargingState.NotCharging)
            {
                ChargingState = ChargingState.NotCharging;
                events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
            }
            return;
        }

        if (BatteryLevel >= Parameters.TargetChargeLevel)
        {
            if (State != DeviceState.Idle || ChargingState != ChargingState.FullyCharged)
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.FullyCharged;
                events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
            }
            return;
        }

        if (State != DeviceState.Charging)
        {
            State = DeviceState.Charging;
            ChargingState = ChargingState.Charging;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }

        BatteryLevel = BatteryModel.Charge(BatteryLevel, Parameters.ChargeRatePerSecond, delta);
        _sinceStatusReport += delta;

        if (BatteryLevel >= Parameters.TargetChargeLevel)
        {
            BatteryLevel = Parameters.TargetChargeLevel;
            State = DeviceState.Idle;
            ChargingState = ChargingState.FullyCharged;
            _sinceStatusReport = TimeSpan.Zero;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }
        else if (_sinceStatusReport >= TimeSpan.FromSeconds(Parameters.StatusReportIntervalSeconds))
        {
            _sinceStatusReport = TimeSpan.Zero;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }
    }

    public override void ResetToDefault()
    {
        base.ResetToDefault();
        _world?.Unbind(this);
    }

    protected override void OnResetToDefault()
    {
        BatteryLevel = _initialBattery;
        ChargingState = ChargingState.NotCharging;
        IsLoaded = false;
        InHoist = false;
        HoistId = null;
        _pendingLoadState = null;
        _pendingHoistId = null;
        _sinceStatusReport = TimeSpan.Zero;
        _dirtyStatus = false;
    }

    /// <summary>
    /// 所在提升机复位时由 SimulationWorld 触发：安全解除轿厢绑定并退回安全外侧格（或初始位置），
    /// 置脏标志使下一次 Tick 经该穿梭车专属 TCP 端口自动推送 StatusReport。
    /// </summary>
    public void ForceDetachFromHoist(Position? fallbackPosition = null)
    {
        ExecuteLocked(() =>
        {
            var wasInHoist = InHoist;
            var wasHoistCommand = _pendingHoistId is not null
                || string.Equals(LastCommand, DeviceCommands.ExitHoist, StringComparison.OrdinalIgnoreCase);

            InHoist = false;
            HoistId = null;
            _pendingHoistId = null;

            if (wasHoistCommand)
            {
                ClearActiveCommandCore();
                _pendingLoadState = null;
                if (State == DeviceState.Busy)
                    State = DeviceState.Idle;
            }

            if (wasInHoist
                || (_grid.Contains(CurrentPosition.Layer, CurrentPosition.Row, CurrentPosition.Column)
                    && _grid.IsHoistAccess(CurrentPosition.Layer, CurrentPosition.Row, CurrentPosition.Column)))
            {
                CurrentPosition = fallbackPosition ?? FindSafeOutsideNeighbor(CurrentPosition) ?? InitialPosition;
            }

            _dirtyStatus = true;
        });
    }

    private Position? FindSafeOutsideNeighbor(Position from)
    {
        foreach (var (_, rowOffset, columnOffset) in GridMap.Offsets)
        {
            var candidate = new Position(from.Row + rowOffset, from.Column + columnOffset, from.Layer);
            if (_grid.Contains(candidate.Layer, candidate.Row, candidate.Column)
                && !_grid.IsHoistAccess(candidate.Layer, candidate.Row, candidate.Column)
                && _grid.CanMove(from, candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>提升机移动期间由 SimulationWorld 更新车的位置（车在轿厢内）。</summary>
    internal void SetPositionFromHoist(Position position) => UpdatePosition(position);

    protected override DeviceStatus SnapshotCore() =>
        new(DeviceId, DeviceType, State, CurrentPosition, BatteryLevel, ChargingState,
            IsLoaded, InHoist, HoistId);

    private static bool IsCommand(string command, string expected) =>
        string.Equals(command, expected, StringComparison.OrdinalIgnoreCase);
}
