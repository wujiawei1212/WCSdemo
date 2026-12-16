using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

/// <summary>穿梭车承接业务任务的资格分级。</summary>
public enum ShuttleWorkEligibility
{
    /// <summary>不可用（离线、故障、电量低于低电量门禁，或充电中但电量未严格高于可中断阈值）。</summary>
    Unavailable,

    /// <summary>空闲就绪，可直接承接业务任务。</summary>
    IdleReady,

    /// <summary>在充电桩充电中且电量严格高于可中断阈值，可在无空闲/闲时赴桩车时中断充电接单。</summary>
    InterruptibleCharging,
}

/// <summary>电量调度单轮评估生成的动作指令基类。</summary>
public abstract record BatteryAction(string DeviceId);

/// <summary>生成低电量强制自动充电任务指令。</summary>
public sealed record CreateChargeTaskAction(
    string DeviceId,
    int Priority,
    string SourceCode,
    string TargetStationCode) : BatteryAction(DeviceId);

/// <summary>生成闲时补电任务指令（低优先级，可被业务任务抢占）。</summary>
public sealed record CreateIdleChargeTaskAction(
    string DeviceId,
    int Priority,
    string SourceCode,
    string TargetStationCode) : BatteryAction(DeviceId);

/// <summary>生成充满离桩至安全待命格的移动任务指令。</summary>
public sealed record CreateLeaveChargerTaskAction(
    string DeviceId,
    int Priority,
    string SourceStationCode,
    string TargetStandbyCode) : BatteryAction(DeviceId);

/// <summary>本层暂无满足连通性底线的离桩待命格，通知原地等待重试。</summary>
public sealed record StandbyUnavailableAction(
    string DeviceId,
    int Layer,
    string Reason) : BatteryAction(DeviceId);

/// <summary>穿梭车电量门禁、自动充电、闲时补电与充满离桩调度策略。</summary>
public sealed class BatteryChargeScheduler
{
    /// <summary>闲时补电任务优先级（低于全部业务任务 50–90）。</summary>
    public const int IdleChargeTaskPriority = 10;

    private static readonly IReadOnlySet<GridCoord> EmptyCoords = new HashSet<GridCoord>();

    private readonly DeviceStateStore _stateStore;
    private readonly SpaceReservationManager _reservations;
    private readonly RoutePlanner _routePlanner;
    private readonly HoistScheduler _hoistScheduler;

    /// <summary>初始化电量与充放电调度器。</summary>
    public BatteryChargeScheduler(
        DeviceStateStore stateStore,
        SpaceReservationManager reservations,
        RoutePlanner routePlanner,
        HoistScheduler hoistScheduler)
    {
        _stateStore = stateStore;
        _reservations = reservations;
        _routePlanner = routePlanner;
        _hoistScheduler = hoistScheduler;
    }

    /// <summary>解析指定穿梭车生效的充电策略（单车独立覆盖优先于全局默认策略）。</summary>
    public ChargingPolicy ResolvePolicy(
        string deviceId,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies) =>
        perDevicePolicies.TryGetValue(deviceId, out var overridePolicy)
            ? overridePolicy
            : globalPolicy;

    /// <summary>评估穿梭车当前承接业务任务的资格分级。</summary>
    public ShuttleWorkEligibility EvaluateWorkEligibility(DeviceRuntimeState shuttleState, ChargingPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(shuttleState);
        ArgumentNullException.ThrowIfNull(policy);

        if (shuttleState.State == DeviceRunState.Charging)
        {
            // 仅当充电电量严格高于可中断阈值时才允许业务任务打断充电；刚好等于或低于阈值继续充电保底
            if (shuttleState.BatteryLevel is double chargingBattery
                && chargingBattery > policy.ChargeInterruptibleThreshold)
            {
                return ShuttleWorkEligibility.InterruptibleCharging;
            }

            return ShuttleWorkEligibility.Unavailable;
        }

        if (shuttleState.State is DeviceRunState.Fault or DeviceRunState.Offline)
            return ShuttleWorkEligibility.Unavailable;

        if (shuttleState.BatteryLevel is not double battery)
            return ShuttleWorkEligibility.IdleReady;

        // 低于紧急或低电量阈值均不接新搬运任务（符合设计 5.5）
        return battery >= policy.LowBatteryThreshold
            && battery >= policy.CriticalBatteryThreshold
            ? ShuttleWorkEligibility.IdleReady
            : ShuttleWorkEligibility.Unavailable;
    }

    /// <summary>判断穿梭车是否处于可直接承接业务任务的空闲就绪状态。</summary>
    public bool CanAcceptNewWork(DeviceRuntimeState shuttleState, ChargingPolicy policy) =>
        EvaluateWorkEligibility(shuttleState, policy) == ShuttleWorkEligibility.IdleReady;

    /// <summary>将配置中的充电任务优先级映射为调度队列整数权重。</summary>
    public int ToTaskPriority(ChargingPriority priority) => priority switch
    {
        ChargingPriority.Low => 40,
        ChargingPriority.Normal => 65,
        ChargingPriority.High => 95,
        _ => 95,
    };

    /// <summary>
    /// 扫描全仓在线空闲穿梭车，按“充满离桩 &amp; 低电量强制充电 &gt; 闲时补电”两轮评估生成电量动作。
    /// </summary>
    public IReadOnlyList<BatteryAction> EvaluateShuttles(
        WcsGridTopology topology,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies,
        IReadOnlySet<string> busyShuttleIds,
        IReadOnlySet<string> activeChargeShuttleIds,
        IReadOnlySet<GridCoord>? reservedChargeTargetCoords = null,
        IReadOnlyDictionary<string, DateTimeOffset>? shuttleIdleSince = null,
        DateTimeOffset? now = null,
        bool hasQueuedBusinessTasks = false)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var actions = new List<BatteryAction>();
        var claimedStationsThisTick = new HashSet<GridCoord>();
        var claimedStandbyThisTick = new HashSet<GridCoord>();
        var idleChargeCandidates = new List<(string DeviceId, GridCoord Pos, double BatteryLevel)>();

        // 第一轮：优先评估充满离桩与低电量强制充电，保证强制充电始终优先于闲时补电抢占可用充电桩
        foreach (var shuttle in topology.GetShuttles())
        {
            var state = _stateStore.TryGet(shuttle.DeviceId);
            if (state is null || !state.IsConnected || !state.HasReported || state.Position is null)
                continue;

            if (state.InHoist || state.IsLoaded)
                continue;

            if (busyShuttleIds.Contains(shuttle.DeviceId) || activeChargeShuttleIds.Contains(shuttle.DeviceId))
                continue;

            var pos = state.Position.Value;
            var currentStation = topology.TryGetChargingStationAt(pos);
            var atStation = currentStation is not null;
            var policy = ResolvePolicy(shuttle.DeviceId, globalPolicy, perDevicePolicies);
            var priority = ToTaskPriority(policy.ChargeTaskPriority);

            // 1. 停靠在充电桩且已充满 -> 生成离桩移动任务至距离当前桩最近的待命格
            if (atStation && state.State == DeviceRunState.Idle && state.ChargingState == DeviceChargingState.FullyCharged)
            {
                var standbyCoord = SelectAvailableStandbyCoord(topology, pos, shuttle.DeviceId, claimedStandbyThisTick);
                if (standbyCoord.HasValue)
                {
                    claimedStandbyThisTick.Add(standbyCoord.Value);
                    var standbyCode = WcsGridTopology.FormatLocationCode(
                        standbyCoord.Value.Row, standbyCoord.Value.Column, standbyCoord.Value.Layer);
                    actions.Add(new CreateLeaveChargerTaskAction(
                        shuttle.DeviceId, priority, currentStation!.Code, standbyCode));
                }
                else
                {
                    actions.Add(new StandbyUnavailableAction(
                        shuttle.DeviceId, pos.Layer, $"第 {pos.Layer} 层暂无可用离桩待命格，原地等待重试"));
                }
                continue;
            }

            // 2. 空闲且不在充电桩上且电量低于低电量阈值 -> 强制自动充电（优先同层，同层无桩时跨层）
            if (!atStation
                && state.State == DeviceRunState.Idle
                && state.BatteryLevel is double level
                && level < policy.LowBatteryThreshold)
            {
                var targetStation = SelectAvailableChargingStation(
                    topology, pos, shuttle.DeviceId, reservedChargeTargetCoords, claimedStationsThisTick);
                if (targetStation is not null)
                {
                    var targetCoord = new GridCoord(targetStation.Layer, targetStation.Row, targetStation.Column);
                    claimedStationsThisTick.Add(targetCoord);
                    var sourceCode = WcsGridTopology.FormatLocationCode(pos.Row, pos.Column, pos.Layer);
                    actions.Add(new CreateChargeTaskAction(
                        shuttle.DeviceId, priority, sourceCode, targetStation.Code));
                }
                continue;
            }

            // 3. 记录满足闲时补电前置条件的候选穿梭车，留待第二轮使用剩余空闲充电桩
            if (!hasQueuedBusinessTasks
                && shuttleIdleSince is not null
                && now.HasValue
                && !atStation
                && state.State == DeviceRunState.Idle
                && state.BatteryLevel is double idleLevel
                && idleLevel >= policy.LowBatteryThreshold
                && idleLevel < policy.IdleChargeTriggerThreshold
                && shuttleIdleSince.TryGetValue(shuttle.DeviceId, out var idleSince)
                && now.Value - idleSince >= TimeSpan.FromMinutes(policy.IdleChargeDelayMinutes))
            {
                idleChargeCandidates.Add((shuttle.DeviceId, pos, idleLevel));
            }
        }

        // 第二轮：按电量从低到高分配剩余可用充电桩生成闲时补电任务
        idleChargeCandidates.Sort(static (a, b) =>
        {
            var cmp = a.BatteryLevel.CompareTo(b.BatteryLevel);
            return cmp != 0 ? cmp : string.Compare(a.DeviceId, b.DeviceId, StringComparison.Ordinal);
        });

        foreach (var candidate in idleChargeCandidates)
        {
            var targetStation = SelectAvailableChargingStation(
                topology, candidate.Pos, candidate.DeviceId, reservedChargeTargetCoords, claimedStationsThisTick);
            if (targetStation is not null)
            {
                var targetCoord = new GridCoord(targetStation.Layer, targetStation.Row, targetStation.Column);
                claimedStationsThisTick.Add(targetCoord);
                var sourceCode = WcsGridTopology.FormatLocationCode(
                    candidate.Pos.Row, candidate.Pos.Column, candidate.Pos.Layer);
                actions.Add(new CreateIdleChargeTaskAction(
                    candidate.DeviceId, IdleChargeTaskPriority, sourceCode, targetStation.Code));
            }
        }

        return actions;
    }

    private ChargingStation? SelectAvailableChargingStation(
        WcsGridTopology topology,
        GridCoord shuttlePos,
        string shuttleId,
        IReadOnlySet<GridCoord>? reservedChargeTargetCoords,
        HashSet<GridCoord> claimedStationsThisTick)
    {
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);
        var otherPhysical = _reservations.GetPhysicalCellsByOthers(shuttleId);

        bool IsStationAvailable(GridCoord coord) =>
            !_reservations.IsChargingStationOccupiedByOther(coord, shuttleId)
            && (reservedChargeTargetCoords is null || !reservedChargeTargetCoords.Contains(coord))
            && !claimedStationsThisTick.Contains(coord)
            && !otherPhysical.Contains(coord);

        // 1. 同层优先：优先选择当前层无物理阻挡且路径最短的空闲充电桩，其次当前层静态可达且距离最近的空闲充电桩
        ChargingStation? bestSameLayer = null;
        var bestSameLayerConflictPenalty = int.MaxValue;
        var bestSameLayerDistance = int.MaxValue;

        foreach (var station in topology.GetChargingStations(shuttlePos.Layer))
        {
            var coord = new GridCoord(station.Layer, station.Row, station.Column);
            if (!IsStationAvailable(coord))
                continue;

            var conflictFreePath = _routePlanner.FindPath(
                topology,
                shuttlePos,
                coord,
                isLoaded: false,
                EmptyCoords,
                occupiedStations,
                otherPhysical,
                preferConflictFree: true,
                allowFallbackOnDynamicBlock: false,
                avoidGoalIfDynamicBlocked: true,
                allowHoistAccess: false);

            var path = conflictFreePath ?? _routePlanner.FindPath(
                topology,
                shuttlePos,
                coord,
                isLoaded: false,
                EmptyCoords,
                occupiedStations,
                dynamicAvoidCells: null,
                preferConflictFree: false,
                allowFallbackOnDynamicBlock: true,
                avoidGoalIfDynamicBlocked: false,
                allowHoistAccess: false);

            if (path is null)
                continue;

            var conflictPenalty = conflictFreePath is not null ? 0 : 1;
            var distance = path.Count - 1;
            if (bestSameLayer is null
                || conflictPenalty < bestSameLayerConflictPenalty
                || (conflictPenalty == bestSameLayerConflictPenalty && distance < bestSameLayerDistance)
                || (conflictPenalty == bestSameLayerConflictPenalty
                    && distance == bestSameLayerDistance
                    && string.Compare(station.Code, bestSameLayer.Code, StringComparison.Ordinal) < 0))
            {
                bestSameLayer = station;
                bestSameLayerConflictPenalty = conflictPenalty;
                bestSameLayerDistance = distance;
            }
        }

        // 同层已有可达空桩时不再跨层寻找，避免无谓占用提升机
        if (bestSameLayer is not null)
            return bestSameLayer;

        // 2. 同层无可用充电桩时：遍历其他层空闲充电桩，校验经健康提升机跨层可达，按层差最小 -> 综合路由代价最小 -> 编码字典序择优
        ChargingStation? bestCrossLayer = null;
        var bestLayerDiff = int.MaxValue;
        var bestHoistScore = int.MaxValue;

        foreach (var station in topology.GetAllChargingStations())
        {
            if (station.Layer == shuttlePos.Layer)
                continue;

            var coord = new GridCoord(station.Layer, station.Row, station.Column);
            if (!IsStationAvailable(coord))
                continue;

            var hoist = _hoistScheduler.SelectBestHoist(
                topology,
                shuttleId,
                shuttlePos,
                shuttlePos.Layer,
                station.Layer,
                isLoaded: false,
                EmptyCoords,
                targetCoord: coord);

            if (hoist is null)
                continue;

            var layerDiff = Math.Abs(station.Layer - shuttlePos.Layer);
            if (bestCrossLayer is null
                || layerDiff < bestLayerDiff
                || (layerDiff == bestLayerDiff && hoist.Score < bestHoistScore)
                || (layerDiff == bestLayerDiff
                    && hoist.Score == bestHoistScore
                    && string.Compare(station.Code, bestCrossLayer.Code, StringComparison.Ordinal) < 0))
            {
                bestCrossLayer = station;
                bestLayerDiff = layerDiff;
                bestHoistScore = hoist.Score;
            }
        }

        return bestCrossLayer;
    }

    private GridCoord? SelectAvailableStandbyCoord(
        WcsGridTopology topology,
        GridCoord fromCoord,
        string shuttleId,
        HashSet<GridCoord> claimedStandbyThisTick)
    {
        var occupiedByOthers = _reservations.GetOccupiedCellsByOthers(shuttleId);
        var physicalByOthers = _reservations.GetPhysicalCellsByOthers(shuttleId);
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);

        var otherShuttlesOnSameLayer = new HashSet<GridCoord>();
        foreach (var other in topology.GetShuttles())
        {
            if (string.Equals(other.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
                continue;

            var otherState = _stateStore.TryGet(other.DeviceId);
            // 仅把同层在轨且不在充电桩上的健康穿梭车计入需保持连通性的同伴（在桩车已由 occupiedStations 覆盖）
            if (otherState is { IsConnected: true, HasReported: true, InHoist: false, Position: GridCoord otherPos }
                && otherPos.Layer == fromCoord.Layer
                && otherState.State is not (DeviceRunState.Fault or DeviceRunState.Offline)
                && !topology.IsChargingStation(otherPos))
            {
                otherShuttlesOnSameLayer.Add(otherPos);
            }
        }

        return ChargingStandbyEvaluator.SelectSafeStandbyCoord(
            topology,
            _routePlanner,
            fromCoord,
            occupiedByOthers,
            physicalByOthers,
            occupiedStations,
            claimedStandbyThisTick,
            otherShuttlesOnSameLayer);
    }
}
