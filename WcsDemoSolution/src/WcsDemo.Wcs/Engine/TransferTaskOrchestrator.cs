using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

/// <summary>业务任务选车三级优先级。</summary>
public enum ShuttleSelectionTier
{
    /// <summary>第 0 级：纯空闲、未在充电、未触发闲时补电的可用穿梭车。</summary>
    Idle = 0,

    /// <summary>第 1 级：闲时补电排队或赴桩途中的可抢占穿梭车。</summary>
    IdleChargeEnRoute = 1,

    /// <summary>第 2 级：在充电桩充电中且电量严格高于可中断阈值的穿梭车。</summary>
    InterruptibleCharging = 2,
}

/// <summary>穿梭车选型结果（含所属优先级档位与可选待抢占闲时补电任务编号）。</summary>
public sealed record ShuttleSelectionResult(
    string ShuttleId,
    ShuttleSelectionTier Tier,
    long? PreemptTaskId = null);

/// <summary>10 类 WCS 任务编排器：新任务拆解 + 重启后按设备实报位置重规划。</summary>
public sealed class TransferTaskOrchestrator
{
    private const int DeferredIdleChargePenalty = 10_000;

    private readonly RoutePlanner _routePlanner;
    private readonly HoistScheduler _hoistScheduler;
    private readonly SpaceReservationManager _reservations;
    private readonly DeviceStateStore _stateStore;
    private readonly WcsOptions _options;

    /// <summary>初始化搬运任务编排器。</summary>
    public TransferTaskOrchestrator(
        RoutePlanner routePlanner,
        HoistScheduler hoistScheduler,
        SpaceReservationManager reservations,
        DeviceStateStore stateStore,
        IOptions<WcsOptions> options)
    {
        _routePlanner = routePlanner;
        _hoistScheduler = hoistScheduler;
        _reservations = reservations;
        _stateStore = stateStore;
        _options = options.Value;
    }

    /// <summary>向后兼容的选车包装：仅基于布尔可接单门禁选车并返回车号。</summary>
    public string? SelectShuttleForTask(
        WcsGridTopology topology,
        TransferTask task,
        IReadOnlySet<string> busyShuttleIds,
        IReadOnlySet<GridCoord> blockedCargoCells,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies,
        Func<DeviceRuntimeState, ChargingPolicy, bool> canAcceptWork)
    {
        return SelectShuttleCandidateForTask(
            topology,
            task,
            busyShuttleIds,
            blockedCargoCells,
            globalPolicy,
            perDevicePolicies,
            (state, policy) => canAcceptWork(state, policy)
                ? ShuttleWorkEligibility.IdleReady
                : ShuttleWorkEligibility.Unavailable)?.ShuttleId;
    }

    /// <summary>
    /// 按三级优先级为任务选车：
    /// Tier 0（纯空闲）&gt; Tier 1（闲时补电排队或赴桩途中可抢占）&gt; Tier 2（充电中且电量严格高于可中断阈值）。
    /// </summary>
    public ShuttleSelectionResult? SelectShuttleCandidateForTask(
        WcsGridTopology topology,
        TransferTask task,
        IReadOnlySet<string> busyShuttleIds,
        IReadOnlySet<GridCoord> blockedCargoCells,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies,
        Func<DeviceRuntimeState, ChargingPolicy, ShuttleWorkEligibility> evaluateWorkEligibility,
        IReadOnlyDictionary<string, long>? preemptableIdleChargeTasksByShuttle = null,
        IReadOnlySet<string>? preferredDeferredIdleChargeShuttles = null)
    {
        // 充放电、离桩、离输送线与让道任务均按 OrderNo 固定绑定目标穿梭车，不参与跨车选型打分
        if (task.Type is TransferTaskType.Charge
            or TransferTaskType.LeaveCharger
            or TransferTaskType.IdleCharge
            or TransferTaskType.LeaveConveyor
            or TransferTaskType.Yield)
        {
            if (string.IsNullOrWhiteSpace(task.OrderNo))
                return null;
            var owner = _stateStore.TryGet(task.OrderNo);
            if (owner is null || !owner.IsConnected || !owner.HasReported || owner.Position is null)
                return null;
            // Charge/LeaveCharger 需兼容刚进桩处于 Charging 态但仍允许触发离桩或重入的场景；
            // 而 IdleCharge/LeaveConveyor/Yield 必须排除已在 Charging 态的车辆
            var rejectCharging = task.Type is TransferTaskType.IdleCharge
                or TransferTaskType.LeaveConveyor
                or TransferTaskType.Yield;
            if (busyShuttleIds.Contains(owner.DeviceId)
                || owner.State is DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline
                || (rejectCharging && owner.State == DeviceRunState.Charging)
                || owner.IsLoaded || owner.InHoist)
                return null;
            return new ShuttleSelectionResult(owner.DeviceId, ShuttleSelectionTier.Idle);
        }

        if (!TryResolveTaskOriginCoord(topology, task, out var taskAnchor))
            return null;

        ShuttleSelectionResult? best = null;
        var bestTier = (ShuttleSelectionTier)int.MaxValue;
        var bestScore = int.MaxValue;

        foreach (var shuttle in topology.GetShuttles())
        {
            var state = _stateStore.TryGet(shuttle.DeviceId);
            if (state is null || !state.IsConnected || !state.HasReported || state.Position is null)
                continue;

            if (state.State is DeviceRunState.Fault or DeviceRunState.Offline)
                continue;

            if (state.IsLoaded)
                continue;

            var policy = perDevicePolicies.TryGetValue(shuttle.DeviceId, out var overridePolicy)
                ? overridePolicy
                : globalPolicy;

            ShuttleSelectionTier tier;
            long? candidatePreemptTaskId = null;
            var deferredPenalty = 0;

            if (preemptableIdleChargeTasksByShuttle is not null
                && preemptableIdleChargeTasksByShuttle.TryGetValue(shuttle.DeviceId, out var preemptTaskId)
                && state.State != DeviceRunState.Charging)
            {
                // 闲时补电赴桩途中电量若已跌破低电量/紧急门禁，禁止抢占改派业务任务
                if (state.BatteryLevel is double tier1Battery
                    && (tier1Battery < policy.LowBatteryThreshold || tier1Battery < policy.CriticalBatteryThreshold))
                {
                    continue;
                }

                if (evaluateWorkEligibility(state, policy) != ShuttleWorkEligibility.IdleReady)
                    continue;

                tier = ShuttleSelectionTier.IdleChargeEnRoute;
                candidatePreemptTaskId = preemptTaskId;
                if (preferredDeferredIdleChargeShuttles is not null
                    && preferredDeferredIdleChargeShuttles.Contains(shuttle.DeviceId))
                {
                    deferredPenalty = DeferredIdleChargePenalty;
                }
            }
            else
            {
                if (busyShuttleIds.Contains(shuttle.DeviceId))
                    continue;

                if (state.State == DeviceRunState.Busy || state.InHoist)
                    continue;

                var eligibility = evaluateWorkEligibility(state, policy);
                if (eligibility == ShuttleWorkEligibility.IdleReady && state.State != DeviceRunState.Charging)
                {
                    tier = ShuttleSelectionTier.Idle;
                }
                else if (eligibility == ShuttleWorkEligibility.InterruptibleCharging
                    && state.State == DeviceRunState.Charging)
                {
                    tier = ShuttleSelectionTier.InterruptibleCharging;
                }
                else
                {
                    continue;
                }
            }

            // 逐车排除其自身持有的充电桩锁，避免充电桩上的候选车误判自身所在格被阻挡
            var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttle.DeviceId);
            var shuttleCoord = state.Position.Value;
            int? distanceScore = null;
            if (shuttleCoord.Layer == taskAnchor.Layer)
            {
                var path = _routePlanner.FindPath(
                    topology, shuttleCoord, taskAnchor, isLoaded: false,
                    blockedCargoCells, occupiedStations);
                if (path is not null)
                    distanceScore = path.Count - 1;
            }
            else
            {
                var hoist = _hoistScheduler.SelectBestHoist(
                    topology, shuttle.DeviceId, shuttleCoord, shuttleCoord.Layer, taskAnchor.Layer,
                    isLoaded: false, blockedCargoCells, targetCoord: taskAnchor);
                if (hoist is not null)
                    distanceScore = 100 + hoist.Score;
            }

            // 同档位内电量越高罚分越小，引导调度轻微倾向剩余电量更充沛的穿梭车
            var batteryBonus = (int)((100 - (state.BatteryLevel ?? 100)) / 5);
            int totalScore;
            if (distanceScore.HasValue)
            {
                totalScore = distanceScore.Value + batteryBonus + deferredPenalty;
            }
            else if (tier == ShuttleSelectionTier.IdleChargeEnRoute && state.InHoist)
            {
                // 单提升机载本车跨层等暂不可寻路场景下仍允许命中 Tier 1，触发抢占等待安全出梯
                totalScore = DeferredIdleChargePenalty + batteryBonus;
            }
            else
            {
                continue;
            }

            if (best is null
                || tier < bestTier
                || (tier == bestTier && totalScore < bestScore))
            {
                best = new ShuttleSelectionResult(shuttle.DeviceId, tier, candidatePreemptTaskId);
                bestTier = tier;
                bestScore = totalScore;
            }
        }

        return best;
    }

    /// <summary>按任务类型与起始坐标为新接单任务拆解有序执行阶段序列。</summary>
    public IReadOnlyList<ExecutionStage>? BuildStagesForNewTask(
        WcsGridTopology topology,
        TransferTask task,
        string shuttleId,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        var shuttleState = _stateStore.TryGet(shuttleId);
        if (shuttleState?.Position is null)
            return null;

        var shuttleCoord = shuttleState.Position.Value;

        switch (task.Type)
        {
            case TransferTaskType.Inbound:
                return BuildInboundStages(topology, task, shuttleId, shuttleCoord, blockedCargoCells);

            case TransferTaskType.Outbound:
                return BuildOutboundStages(topology, task, shuttleId, shuttleCoord, blockedCargoCells);

            case TransferTaskType.Move:
            case TransferTaskType.Clearance:
            case TransferTaskType.Restore:
                return BuildPointToPointMoveStages(
                    topology, task, shuttleId, shuttleCoord, isAlreadyLoaded: false, blockedCargoCells);

            case TransferTaskType.Charge:
            case TransferTaskType.IdleCharge:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var stationCoord))
                    return null;
                return BuildShuttleReachStages(
                    topology, shuttleId, shuttleCoord, stationCoord, isLoaded: false, blockedCargoCells);
            }

            case TransferTaskType.LeaveCharger:
            case TransferTaskType.LeaveConveyor:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var standbyCoord))
                    return null;
                return BuildShuttleReachStages(
                    topology, shuttleId, shuttleCoord, standbyCoord, isLoaded: false, blockedCargoCells);
            }

            case TransferTaskType.Yield:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var yieldCoord))
                    return null;
                // 让道任务严禁跨层或乘提升机
                if (yieldCoord.Layer != shuttleCoord.Layer || topology.IsHoistAccess(yieldCoord))
                    return null;
                return BuildShuttleReachStages(
                    topology, shuttleId, shuttleCoord, yieldCoord, isLoaded: false, blockedCargoCells);
            }

            default:
                return null;
        }
    }

    /// <summary>WCS 重启后根据设备实报位置、载货与在轿厢状态从当前点重规划剩余阶段。</summary>
    public IReadOnlyList<ExecutionStage>? BuildStagesForRecovery(
        WcsGridTopology topology,
        TransferTask task,
        string shuttleId,
        IReadOnlySet<GridCoord> blockedCargoCells,
        IReadOnlyList<TaskStep>? priorSteps = null)
    {
        var state = _stateStore.TryGet(shuttleId);
        if (state?.Position is null)
            return null;

        var stages = new List<ExecutionStage>();
        var currentCoord = state.Position.Value;

        // 若重启时车仍在提升机轿厢内，先 1 格出轿厢到所在层外侧非井道格
        if (state.InHoist && !string.IsNullOrWhiteSpace(state.HoistId))
        {
            var waitingCells = topology.GetHoistWaitingCells(state.HoistId, currentCoord.Layer);
            if (waitingCells.Count == 0)
                return null;

            var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);
            var exitCoord = waitingCells
                .Cast<GridCoord?>()
                .FirstOrDefault(c => (!state.IsLoaded || !blockedCargoCells.Contains(c!.Value))
                    && !occupiedStations.Contains(c!.Value))
                ?? waitingCells[0];

            stages.Add(new ShuttleExitHoistStage(shuttleId, state.HoistId, exitCoord));
            currentCoord = exitCoord;
        }

        switch (task.Type)
        {
            case TransferTaskType.Inbound:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var targetCoord))
                    return null;

                if (state.IsLoaded)
                {
                    var reachTarget = BuildShuttleReachStages(
                        topology, shuttleId, currentCoord, targetCoord, isLoaded: true, blockedCargoCells);
                    if (reachTarget is null) return null;
                    stages.AddRange(reachTarget);
                    stages.Add(new ShuttleForkStage(shuttleId, targetCoord, IsFetch: false, TargetIsBuffer: false));
                    return stages;
                }

                // 仅当输送线已有货、未被他任务占用且当前任务自身已执行过入库输送（已完成或因重启中断）时才跳过输送线阶段
                var conveyorId = ResolveConveyorId(topology, task.SourceCode);
                var hasOwnPriorTransfer = priorSteps is null
                    || priorSteps.Any(s =>
                        string.Equals(s.DeviceId, conveyorId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(s.Command, DeviceCommands.Transfer, StringComparison.OrdinalIgnoreCase)
                        && (s.Status == TaskStepStatus.Completed
                            || string.Equals(s.ErrorCode, "WCS_RESTART", StringComparison.OrdinalIgnoreCase)));
                var skipConveyorTransfer = conveyorId is not null
                    && _stateStore.TryGet(conveyorId)?.IsLoaded == true
                    && !_reservations.IsConveyorPortOccupied(conveyorId, excludeTaskId: task.Id)
                    && hasOwnPriorTransfer;
                var fullInbound = BuildInboundStages(
                    topology, task, shuttleId, currentCoord, blockedCargoCells, skipConveyorTransfer);
                if (fullInbound is null) return null;
                stages.AddRange(fullInbound);
                return stages;
            }

            case TransferTaskType.Outbound:
            {
                if (!topology.TryResolveCode(task.SourceCode, out var sourceCoord))
                    return null;
                var conveyorId = ResolveConveyorId(topology, task.TargetCode);
                if (conveyorId is null || !topology.TryGetConveyorCoord(conveyorId, out var convCoord))
                    return null;

                var conveyorLoaded = _stateStore.TryGet(conveyorId)?.IsLoaded == true;
                var hasCompletedStore = priorSteps is not null && priorSteps.Any(s =>
                    string.Equals(s.Command, DeviceCommands.Store, StringComparison.OrdinalIgnoreCase)
                    && s.Status == TaskStepStatus.Completed);

                // 若穿梭车已放货至输送线、输送线当前有货且未被他任务占用，仅补跑出库输送阶段
                if (!state.IsLoaded
                    && conveyorLoaded
                    && hasCompletedStore
                    && !_reservations.IsConveyorPortOccupied(conveyorId, excludeTaskId: task.Id))
                {
                    stages.Add(new ConveyorTransferStage(
                        conveyorId,
                        _options.ConveyorOutboundFromSegment,
                        _options.ConveyorOutboundToSegment,
                        convCoord,
                        IsInbound: false));
                    return stages;
                }

                if (!state.IsLoaded)
                {
                    var toSource = BuildShuttleReachStages(
                        topology, shuttleId, currentCoord, sourceCoord, isLoaded: false, blockedCargoCells);
                    if (toSource is null) return null;
                    stages.AddRange(toSource);
                    stages.Add(new ShuttleForkStage(shuttleId, sourceCoord, IsFetch: true, TargetIsBuffer: false));
                    currentCoord = sourceCoord;
                }

                var toConveyor = BuildShuttleReachStages(
                    topology, shuttleId, currentCoord, convCoord, isLoaded: true, blockedCargoCells);
                if (toConveyor is null) return null;
                stages.AddRange(toConveyor);
                stages.Add(new ShuttleForkStage(
                    shuttleId, convCoord, IsFetch: false, TargetIsBuffer: false, ConveyorId: conveyorId));
                stages.Add(new ConveyorTransferStage(
                    conveyorId,
                    _options.ConveyorOutboundFromSegment,
                    _options.ConveyorOutboundToSegment,
                    convCoord,
                    IsInbound: false));
                return stages;
            }

            case TransferTaskType.Move:
            case TransferTaskType.Clearance:
            case TransferTaskType.Restore:
            {
                var ptStages = BuildPointToPointMoveStages(
                    topology, task, shuttleId, currentCoord, state.IsLoaded, blockedCargoCells);
                if (ptStages is null) return null;
                stages.AddRange(ptStages);
                return stages;
            }

            case TransferTaskType.Charge:
            case TransferTaskType.IdleCharge:
            case TransferTaskType.LeaveCharger:
            case TransferTaskType.LeaveConveyor:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var targetCoord))
                    return null;
                var reach = BuildShuttleReachStages(
                    topology, shuttleId, currentCoord, targetCoord, isLoaded: false, blockedCargoCells);
                if (reach is null) return null;
                stages.AddRange(reach);
                return stages;
            }

            case TransferTaskType.Yield:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var yieldCoord))
                    return null;
                // 让道任务严禁跨层或乘提升机
                if (yieldCoord.Layer != currentCoord.Layer || topology.IsHoistAccess(yieldCoord))
                    return null;
                var reach = BuildShuttleReachStages(
                    topology, shuttleId, currentCoord, yieldCoord, isLoaded: false, blockedCargoCells);
                if (reach is null) return null;
                stages.AddRange(reach);
                return stages;
            }

            default:
                return null;
        }
    }

    private IReadOnlyList<ExecutionStage>? BuildInboundStages(
        WcsGridTopology topology,
        TransferTask task,
        string shuttleId,
        GridCoord shuttleCoord,
        IReadOnlySet<GridCoord> blockedCargoCells,
        bool skipConveyorTransfer = false)
    {
        if (!topology.TryResolveCode(task.TargetCode, out var targetCoord))
            return null;

        var conveyorId = ResolveConveyorId(topology, task.SourceCode);
        if (conveyorId is null || !topology.TryGetConveyorCoord(conveyorId, out var convCoord))
            return null;

        var stages = new List<ExecutionStage>();
        if (!skipConveyorTransfer)
        {
            stages.Add(new ConveyorTransferStage(
                conveyorId,
                _options.ConveyorInboundFromSegment,
                _options.ConveyorInboundToSegment,
                convCoord,
                IsInbound: true));
        }

        // 空载穿梭车前往 1 层输送线格（若当前不在 1 层则乘提升机下楼）
        var toConveyor = BuildShuttleReachStages(
            topology, shuttleId, shuttleCoord, convCoord, isLoaded: false, blockedCargoCells);
        if (toConveyor is null)
            return null;
        stages.AddRange(toConveyor);
        stages.Add(new ShuttleForkStage(
            shuttleId, convCoord, IsFetch: true, TargetIsBuffer: false, ConveyorId: conveyorId));

        // 载货穿梭车从输送线格前往目标库位（若目标在其他层则乘提升机跨层）
        var toTarget = BuildShuttleReachStages(
            topology, shuttleId, convCoord, targetCoord, isLoaded: true, blockedCargoCells);
        if (toTarget is null)
            return null;
        stages.AddRange(toTarget);
        stages.Add(new ShuttleForkStage(shuttleId, targetCoord, IsFetch: false, TargetIsBuffer: false));
        return stages;
    }

    private IReadOnlyList<ExecutionStage>? BuildOutboundStages(
        WcsGridTopology topology,
        TransferTask task,
        string shuttleId,
        GridCoord shuttleCoord,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        if (!topology.TryResolveCode(task.SourceCode, out var sourceCoord))
            return null;

        var conveyorId = ResolveConveyorId(topology, task.TargetCode);
        if (conveyorId is null || !topology.TryGetConveyorCoord(conveyorId, out var convCoord))
            return null;

        var stages = new List<ExecutionStage>();

        // 穿梭车（空载）前往源库位取货
        var toSource = BuildShuttleReachStages(
            topology, shuttleId, shuttleCoord, sourceCoord, isLoaded: false, blockedCargoCells);
        if (toSource is null)
            return null;
        stages.AddRange(toSource);
        stages.Add(new ShuttleForkStage(shuttleId, sourceCoord, IsFetch: true, TargetIsBuffer: false));

        // 穿梭车（载货）前往 1 层目标输送线格放货（若不同层则乘提升机跨层）
        var toConveyor = BuildShuttleReachStages(
            topology, shuttleId, sourceCoord, convCoord, isLoaded: true, blockedCargoCells);
        if (toConveyor is null)
            return null;
        stages.AddRange(toConveyor);
        stages.Add(new ShuttleForkStage(
            shuttleId, convCoord, IsFetch: false, TargetIsBuffer: false, ConveyorId: conveyorId));

        stages.Add(new ConveyorTransferStage(
            conveyorId,
            _options.ConveyorOutboundFromSegment,
            _options.ConveyorOutboundToSegment,
            convCoord,
            IsInbound: false));
        return stages;
    }

    private IReadOnlyList<ExecutionStage>? BuildPointToPointMoveStages(
        WcsGridTopology topology,
        TransferTask task,
        string shuttleId,
        GridCoord currentCoord,
        bool isAlreadyLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        if (!topology.TryResolveCode(task.SourceCode, out var sourceCoord)
            || !topology.TryResolveCode(task.TargetCode, out var targetCoord))
        {
            return null;
        }

        var stages = new List<ExecutionStage>();
        var cursor = currentCoord;

        if (!isAlreadyLoaded)
        {
            var toSource = BuildShuttleReachStages(
                topology, shuttleId, cursor, sourceCoord, isLoaded: false, blockedCargoCells);
            if (toSource is null)
                return null;
            stages.AddRange(toSource);
            // Restore 从缓冲位取回（源在缓冲位），Clearance 将货物暂存到缓冲位（目标在缓冲位），二者语义相反
            stages.Add(new ShuttleForkStage(
                shuttleId, sourceCoord, IsFetch: true,
                TargetIsBuffer: task.Type == TransferTaskType.Restore));
            cursor = sourceCoord;
        }

        var toTarget = BuildShuttleReachStages(
            topology, shuttleId, cursor, targetCoord, isLoaded: true, blockedCargoCells);
        if (toTarget is null)
            return null;
        stages.AddRange(toTarget);
        stages.Add(new ShuttleForkStage(
            shuttleId, targetCoord, IsFetch: false,
            TargetIsBuffer: task.Type == TransferTaskType.Clearance));
        return stages;
    }

    private IReadOnlyList<ExecutionStage>? BuildShuttleReachStages(
        WcsGridTopology topology,
        string shuttleId,
        GridCoord from,
        GridCoord to,
        bool isLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        var stages = new List<ExecutionStage>();
        if (from.Layer == to.Layer)
        {
            if (from != to)
                stages.Add(new ShuttleMoveStage(shuttleId, to, isLoaded));
            return stages;
        }

        var hoist = _hoistScheduler.SelectBestHoist(
            topology, shuttleId, from, from.Layer, to.Layer, isLoaded, blockedCargoCells, targetCoord: to);
        if (hoist is null)
            return null;

        // 跨层直接进入 HoistTransferStage：在 ApproachingAndCallingLift 中异步并发推进穿梭车到外侧等候格与提升机空箱呼梯
        stages.Add(new HoistTransferStage(
            shuttleId,
            hoist.HoistId,
            from.Layer,
            to.Layer,
            hoist.SourceAccess,
            hoist.SourceWaitingCoord,
            hoist.TargetAccess,
            hoist.TargetExitCoord,
            isLoaded));

        if (hoist.TargetExitCoord != to)
            stages.Add(new ShuttleMoveStage(shuttleId, to, isLoaded));

        return stages;
    }

    private static string? ResolveConveyorId(WcsGridTopology topology, string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;

        var normalized = code.Trim();
        var conveyors = topology.GetConveyors();
        var matched = conveyors.FirstOrDefault(c =>
            string.Equals(c.DeviceId, normalized, StringComparison.OrdinalIgnoreCase));
        return matched?.DeviceId;
    }

    private static bool TryResolveTaskOriginCoord(WcsGridTopology topology, TransferTask task, out GridCoord coord)
    {
        if (task.Type == TransferTaskType.Inbound)
        {
            var conveyorId = ResolveConveyorId(topology, task.SourceCode);
            if (conveyorId is not null && topology.TryGetConveyorCoord(conveyorId, out coord))
                return true;

            return topology.TryResolveCode(task.SourceCode, out coord);
        }

        return topology.TryResolveCode(task.SourceCode, out coord);
    }
}
