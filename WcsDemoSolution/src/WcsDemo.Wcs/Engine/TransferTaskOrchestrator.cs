using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

/// <summary>7 类 WCS 任务编排器：新任务拆解 + 重启后按设备实报位置重规划。</summary>
public sealed class TransferTaskOrchestrator
{
    private readonly RoutePlanner _routePlanner;
    private readonly HoistScheduler _hoistScheduler;
    private readonly SpaceReservationManager _reservations;
    private readonly DeviceStateStore _stateStore;
    private readonly WcsOptions _options;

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

    public string? SelectShuttleForTask(
        WcsGridTopology topology,
        TransferTask task,
        IReadOnlySet<string> busyShuttleIds,
        IReadOnlySet<GridCoord> blockedCargoCells,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies,
        Func<DeviceRuntimeState, ChargingPolicy, bool> canAcceptWork)
    {
        if (task.Type is TransferTaskType.Charge or TransferTaskType.LeaveCharger)
        {
            if (string.IsNullOrWhiteSpace(task.OrderNo))
                return null;
            var owner = _stateStore.TryGet(task.OrderNo);
            if (owner is null || !owner.IsConnected || !owner.HasReported || owner.Position is null)
                return null;
            if (busyShuttleIds.Contains(owner.DeviceId)
                || owner.State is DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline
                || owner.IsLoaded || owner.InHoist)
                return null;
            return owner.DeviceId;
        }

        if (!TryResolveTaskOriginCoord(topology, task, out var taskAnchor))
            return null;

        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(string.Empty);
        string? bestShuttle = null;
        var bestScore = int.MaxValue;

        foreach (var shuttle in topology.GetShuttles())
        {
            if (busyShuttleIds.Contains(shuttle.DeviceId))
                continue;

            var state = _stateStore.TryGet(shuttle.DeviceId);
            if (state is null || !state.IsConnected || !state.HasReported || state.Position is null)
                continue;

            if (state.State is DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline)
                continue;

            if (state.IsLoaded || state.InHoist)
                continue;

            var policy = perDevicePolicies.TryGetValue(shuttle.DeviceId, out var overridePolicy)
                ? overridePolicy
                : globalPolicy;

            if (!canAcceptWork(state, policy))
                continue;

            var shuttleCoord = state.Position.Value;
            int distanceScore;
            if (shuttleCoord.Layer == taskAnchor.Layer)
            {
                var path = _routePlanner.FindPath(
                    topology, shuttleCoord, taskAnchor, isLoaded: false,
                    blockedCargoCells, occupiedStations);
                if (path is null)
                    continue;
                distanceScore = path.Count - 1;
            }
            else
            {
                var hoist = _hoistScheduler.SelectBestHoist(
                    topology, shuttle.DeviceId, shuttleCoord, shuttleCoord.Layer, taskAnchor.Layer,
                    isLoaded: false, blockedCargoCells, targetCoord: taskAnchor);
                if (hoist is null)
                    continue;
                distanceScore = 100 + hoist.Score;
            }

            var batteryBonus = (int)((100 - (state.BatteryLevel ?? 100)) / 5);
            var totalScore = distanceScore + batteryBonus;
            if (totalScore < bestScore)
            {
                bestScore = totalScore;
                bestShuttle = shuttle.DeviceId;
            }
        }

        return bestShuttle;
    }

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
            {
                if (!topology.TryResolveCode(task.TargetCode, out var stationCoord))
                    return null;
                return BuildShuttleReachStages(
                    topology, shuttleId, shuttleCoord, stationCoord, isLoaded: false, blockedCargoCells);
            }

            case TransferTaskType.LeaveCharger:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var standbyCoord))
                    return null;
                return BuildShuttleReachStages(
                    topology, shuttleId, shuttleCoord, standbyCoord, isLoaded: false, blockedCargoCells);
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
            case TransferTaskType.LeaveCharger:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var targetCoord))
                    return null;
                var reach = BuildShuttleReachStages(
                    topology, shuttleId, currentCoord, targetCoord, isLoaded: false, blockedCargoCells);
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
