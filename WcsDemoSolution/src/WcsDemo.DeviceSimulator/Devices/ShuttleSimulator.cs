using System.Text.Json;
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Persistence;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>四向穿梭车：同层网格移动，命令 MoveTo/Fetch/Store/EnterHoist/ExitHoist。</summary>
public sealed class ShuttleSimulator : SimulatedDeviceBase
{
    private readonly GridMap _grid;
    private readonly SimulationWorld? _world;
    private readonly double _initialBattery;
    private bool _chargingSuppressedAtStation;
    private bool? _pendingLoadState;
    private string? _pendingHoistId;
    private bool _dirtyStatus;

    /// <summary>初始化四向穿梭车仿真实例。</summary>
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

    /// <summary>当前电量百分比（0–100）。</summary>
    public double BatteryLevel { get; private set; }

    /// <summary>当前充电状态。</summary>
    public ChargingState ChargingState { get; private set; } = ChargingState.NotCharging;

    /// <summary>穿梭车当前是否载有货物。</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>当前是否位于提升机轿厢内。</summary>
    public bool InHoist { get; private set; }

    /// <summary>所在提升机编号；仅 <see cref="InHoist"/> 为 <c>true</c> 时有值。</summary>
    public string? HoistId { get; private set; }

    /// <summary>校验并规划同层移动/取放货或 1 格进出提升机轿厢指令。</summary>
    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        // 在提升机轿厢内时禁止任何普通移动或取放货，必须先 ExitHoist 驶出轿厢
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
        // 普通移动/取放货寻路必须屏蔽所有 HoistAccess 井道口格，防止穿梭车未经 EnterHoist 坠入或借道井道
        var path = _grid.FindPath(
            CurrentPosition,
            target,
            p => _grid.IsHoistAccess(p.Layer, p.Row, p.Column));
        if (path is null)
        {
            // 二次无屏蔽寻路仅用于区分“途径井道被拦”与“物理完全不可达”，给出更精确的错误码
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
            // 仅当目标格为输送线时校验平台交接互锁；普通库位由 WMS 账面与调度状态保障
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
        // EnterHoist 需同时满足：目标提升机空闲、同层、无独立货物、无已绑穿梭车、位于相邻非井道格、且预留成功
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

        // 任务结束后若已不在充电桩上或进入轿厢，解除充电抑制，以便后续返回充电桩可自动恢复充电
        if (InHoist || !IsAtChargingStation())
            _chargingSuppressedAtStation = false;
    }

    protected override void ApplyBatteryCost(double cost) =>
        BatteryLevel = BatteryModel.Drain(BatteryLevel, cost);

    protected override void OnTick(TimeSpan delta, List<DeviceEvent> events)
    {
        var dirty = _dirtyStatus;
        _dirtyStatus = false;
        var initialCount = events.Count;

        // 仅在不在轿厢内且非 Busy/Fault 时推进自动充电与离桩待机耗电
        if (!InHoist && State is not (DeviceState.Busy or DeviceState.Fault))
            TickCharging(delta, events);

        // 若提升机复位脱离未产生充电态变化事件，补发一次 StatusReport 确保对端及时获知新坐标
        if (dirty && events.Count == initialCount)
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
    }

    /// <summary>
    /// 主动停止当前充电（或在充电桩上抑制自动充电）：切回 Idle + NotCharging，
    /// 直至穿梭车离开充电桩或复位前不再自动恢复充电。
    /// </summary>
    public bool StopCharging()
    {
        var changed = false;
        ExecuteLocked(() =>
        {
            if (InHoist || State is DeviceState.Busy or DeviceState.Fault)
                return;

            var atStation = IsAtChargingStation();
            if (State == DeviceState.Charging
                || (atStation && (!_chargingSuppressedAtStation || ChargingState != ChargingState.NotCharging)))
            {
                _chargingSuppressedAtStation = atStation;
                State = DeviceState.Idle;
                ChargingState = ChargingState.NotCharging;
                ResetStatusReportTimerCore();
                changed = true;
            }
        });
        return changed;
    }

    private bool IsAtChargingStation() =>
        _grid.ChargingStations.Any(s =>
            s.Layer == CurrentPosition.Layer
            && s.Row == CurrentPosition.Row
            && s.Column == CurrentPosition.Column);

    private void TickCharging(TimeSpan delta, List<DeviceEvent> events)
    {
        var atStation = IsAtChargingStation();

        if (!atStation)
        {
            _chargingSuppressedAtStation = false;
            if (State == DeviceState.Charging || ChargingState != ChargingState.NotCharging)
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.NotCharging;
                events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
            }

            // 仅在离桩空闲且未在轿厢内时按 Tick 持续扣减待机耗电
            if (State == DeviceState.Idle && Parameters.StandbyBatteryDrainPerMinute > 0)
            {
                BatteryLevel = BatteryModel.DrainStandby(
                    BatteryLevel,
                    Parameters.StandbyBatteryDrainPerMinute,
                    delta);
            }
            return;
        }

        if (_chargingSuppressedAtStation)
        {
            // 用户主动下发 StopCharging 后保持抑制，直到离开充电桩或设备复位前都不自动恢复充电
            if (State != DeviceState.Idle || ChargingState != ChargingState.NotCharging)
            {
                State = DeviceState.Idle;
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

        if (BatteryLevel >= Parameters.TargetChargeLevel)
        {
            BatteryLevel = Parameters.TargetChargeLevel;
            State = DeviceState.Idle;
            ChargingState = ChargingState.FullyCharged;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }
    }

    /// <summary>复位穿梭车状态至布局默认位置与初始电量，并解除可能存在的轿厢绑定。</summary>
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
        _chargingSuppressedAtStation = false;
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

            if (!IsAtChargingStation())
                _chargingSuppressedAtStation = false;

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

    /// <summary>从持久化快照恢复穿梭车位置、电量、载货、充电抑制与轿厢绑定状态。</summary>
    /// <remarks>须在 Pass 1 完成提升机恢复后调用；若轿厢绑定失效或坐标越界/落入井道格，将安全降级至厢外安全格。</remarks>
    internal void RestoreRuntimeState(DeviceRuntimeSnapshot snapshot, ILogger? logger = null)
    {
        ExecuteLocked(() =>
        {
            var rawState = NormalizePersistedState(snapshot.State);
            var battery = snapshot.BatteryLevel is double level && double.IsFinite(level)
                ? Math.Clamp(level, 0, 100)
                : _initialBattery;

            Position position;
            var inHoist = false;
            string? hoistId = null;

            if (snapshot.InHoist)
            {
                var lift = !string.IsNullOrWhiteSpace(snapshot.HoistId)
                    ? _world?.FindLift(snapshot.HoistId)
                    : null;

                // 仅当目标提升机存在、未独立载货且尚未被其他穿梭车占用时才重建轿厢绑定，避免一对多冲突
                if (lift is not null
                    && !lift.HasCargo
                    && _world!.FindLoadedShuttle(lift.DeviceId) is null)
                {
                    position = lift.CurrentPosition;
                    inHoist = true;
                    hoistId = lift.DeviceId;
                    _world.Bind(hoistId, this);
                }
                else
                {
                    logger?.LogWarning(
                        "穿梭车 {DeviceId} 持久化轿厢绑定 {HoistId} 无效或冲突，已安全降级为厢外状态",
                        DeviceId, snapshot.HoistId);
                    position = ResolveSafeOutsidePosition(snapshot.Position, logger);
                }
            }
            else
            {
                position = ResolveSafeOutsidePosition(snapshot.Position, logger);
                if (snapshot.Position is not null && position != snapshot.Position)
                {
                    logger?.LogWarning(
                        "穿梭车 {DeviceId} 持久化坐标 {RawPosition} 越界或位于井道格，已安全回退至 {SafePosition}",
                        DeviceId, snapshot.Position, position);
                }
            }

            var targetState = rawState == DeviceState.Fault ? DeviceState.Fault : DeviceState.Idle;
            RestoreBaseStateCore(targetState, position);
            BatteryLevel = battery;
            IsLoaded = snapshot.IsLoaded;
            InHoist = inHoist;
            HoistId = hoistId;
            _pendingLoadState = null;
            _pendingHoistId = null;
            _dirtyStatus = false;

            // 恢复在桩充电态时按优先级判定：在轿厢/故障/离桩均禁充 -> 抑制标记 -> 已达目标电量 -> 恢复充电 -> 空闲
            if (InHoist || State == DeviceState.Fault || !IsAtChargingStation())
            {
                ChargingState = ChargingState.NotCharging;
                _chargingSuppressedAtStation = false;
            }
            else if (snapshot.ChargingSuppressedAtStation)
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.NotCharging;
                _chargingSuppressedAtStation = true;
            }
            else if (BatteryLevel >= Parameters.TargetChargeLevel)
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.FullyCharged;
                _chargingSuppressedAtStation = false;
            }
            else if (rawState == DeviceState.Charging || snapshot.ChargingState == ChargingState.Charging)
            {
                State = DeviceState.Charging;
                ChargingState = ChargingState.Charging;
                _chargingSuppressedAtStation = false;
            }
            else
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.NotCharging;
                _chargingSuppressedAtStation = false;
            }
        });
    }

    private Position ResolveSafeOutsidePosition(Position? candidate, ILogger? logger)
    {
        if (candidate is null)
        {
            logger?.LogWarning(
                "穿梭车 {DeviceId} 持久化坐标缺失，已安全回退至初始位置 {InitialPosition}",
                DeviceId, InitialPosition);
            return InitialPosition;
        }

        if (!_grid.Contains(candidate.Layer, candidate.Row, candidate.Column))
            return InitialPosition;

        if (_grid.IsHoistAccess(candidate.Layer, candidate.Row, candidate.Column))
            return FindSafeOutsideNeighbor(candidate) ?? InitialPosition;

        return candidate;
    }

    protected override DeviceRuntimeSnapshot CaptureRuntimeStateCore() =>
        new(
            DeviceId,
            DeviceType,
            NormalizePersistedState(State),
            CurrentPosition,
            BatteryLevel,
            ChargingState,
            IsLoaded,
            InHoist,
            HoistId,
            _chargingSuppressedAtStation);

    private static bool IsCommand(string command, string expected) =>
        string.Equals(command, expected, StringComparison.OrdinalIgnoreCase);
}
