using Microsoft.Extensions.Options;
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
                    isLoaded: false, blockedCargoCells);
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
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        var state = _stateStore.TryGet(shuttleId);
        if (state?.Position is null)
            return null;

        var stages = new List<ExecutionStage>();
        var currentCoord = state.Position.Value;

        // 若重启时车仍在提升机轿厢内，先出轿厢到所在层井道口
        if (state.InHoist && !string.IsNullOrWhiteSpace(state.HoistId))
        {
            var exitAccess = topology.GetHoistAccess(state.HoistId, currentCoord.Layer);
            if (!exitAccess.HasValue)
                return null;
            stages.Add(new ShuttleExitHoistStage(shuttleId, state.HoistId, exitAccess.Value));
            currentCoord = exitAccess.Value;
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

                // 若尚未载货，从头重走入库流程（按需由当前穿梭车位置出发）
                var fullInbound = BuildInboundStages(topology, task, shuttleId, currentCoord, blockedCargoCells);
                if (fullInbound is null) return null;
                stages.AddRange(fullInbound);
                return stages;
            }

            case TransferTaskType.Outbound:
            {
                if (!topology.TryResolveCode(task.SourceCode, out var sourceCoord))
                    return null;
                var conveyorId = ResolveConveyorId(topology, task.TargetCode);
                if (conveyorId is null) return null;

                var anchorCoord = state.IsLoaded ? currentCoord : sourceCoord;
                var hoist = _hoistScheduler.SelectBestHoist(
                    topology, shuttleId, anchorCoord, anchorCoord.Layer, targetLayer: 1,
                    isLoaded: state.IsLoaded, blockedCargoCells);
                if (hoist is null) return null;

                if (!state.IsLoaded)
                {
                    var toSource = BuildShuttleReachStages(
                        topology, shuttleId, currentCoord, sourceCoord, isLoaded: false, blockedCargoCells);
                    if (toSource is null) return null;
                    stages.AddRange(toSource);
                    stages.Add(new ShuttleForkStage(shuttleId, sourceCoord, IsFetch: true, TargetIsBuffer: false));
                    currentCoord = sourceCoord;
                }

                var toHoist = BuildShuttleReachStages(
                    topology, shuttleId, currentCoord, hoist.SourceAccess, isLoaded: true, blockedCargoCells);
                if (toHoist is null) return null;
                stages.AddRange(toHoist);
                stages.Add(new ShuttleForkStage(shuttleId, hoist.SourceAccess, IsFetch: false, TargetIsBuffer: false));
                if (anchorCoord.Layer != 1)
                {
                    stages.Add(new LiftMoveStage(
                        hoist.HoistId, 1, topology.GetHoistAccess(hoist.HoistId, 1)!.Value, null));
                }
                stages.Add(new ConveyorTransferStage(
                    conveyorId, _options.ConveyorOutboundFromSegment, _options.ConveyorOutboundToSegment, null));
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
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        if (!topology.TryResolveCode(task.TargetCode, out var targetCoord))
            return null;

        var conveyorId = ResolveConveyorId(topology, task.SourceCode);
        if (conveyorId is null)
            return null;

        var hoist = _hoistScheduler.SelectBestHoist(
            topology, shuttleId, targetCoord, targetCoord.Layer, targetCoord.Layer,
            isLoaded: true, blockedCargoCells);
        if (hoist is null)
        {
            // 若车当前与目标不同层，按目标层任一井道口可达选型
            hoist = SelectHoistForLayer(topology, targetCoord.Layer);
            if (hoist is null)
                return null;
        }

        var accessOnTargetLayer = topology.GetHoistAccess(hoist.HoistId, targetCoord.Layer);
        if (!accessOnTargetLayer.HasValue)
            return null;

        var stages = new List<ExecutionStage>
        {
            new ConveyorTransferStage(
                conveyorId, _options.ConveyorInboundFromSegment, _options.ConveyorInboundToSegment, null),
            new LiftMoveStage(hoist.HoistId, targetCoord.Layer, accessOnTargetLayer.Value, shuttleId),
        };

        // 穿梭车（空载）从当前位置前往目标层井道口取货
        var toAccess = BuildShuttleReachStages(
            topology, shuttleId, shuttleCoord, accessOnTargetLayer.Value, isLoaded: false, blockedCargoCells);
        if (toAccess is null)
            return null;
        stages.AddRange(toAccess);
        stages.Add(new ShuttleForkStage(shuttleId, accessOnTargetLayer.Value, IsFetch: true, TargetIsBuffer: false));

        // 穿梭车（载货）前往目标库位放货
        var toTarget = BuildShuttleReachStages(
            topology, shuttleId, accessOnTargetLayer.Value, targetCoord, isLoaded: true, blockedCargoCells);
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
        if (conveyorId is null)
            return null;

        var hoist = _hoistScheduler.SelectBestHoist(
            topology, shuttleId, sourceCoord, sourceCoord.Layer, targetLayer: 1,
            isLoaded: true, blockedCargoCells);
        if (hoist is null)
            return null;

        var accessOnLayer1 = topology.GetHoistAccess(hoist.HoistId, 1);
        if (!accessOnLayer1.HasValue)
            return null;

        var stages = new List<ExecutionStage>();

        // 穿梭车（空载）前往源库位取货
        var toSource = BuildShuttleReachStages(
            topology, shuttleId, shuttleCoord, sourceCoord, isLoaded: false, blockedCargoCells);
        if (toSource is null)
            return null;
        stages.AddRange(toSource);
        stages.Add(new ShuttleForkStage(shuttleId, sourceCoord, IsFetch: true, TargetIsBuffer: false));

        // 穿梭车（载货）前往源层井道口放货给提升机
        var toAccess = BuildShuttleReachStages(
            topology, shuttleId, sourceCoord, hoist.SourceAccess, isLoaded: true, blockedCargoCells);
        if (toAccess is null)
            return null;
        stages.AddRange(toAccess);
        stages.Add(new ShuttleForkStage(shuttleId, hoist.SourceAccess, IsFetch: false, TargetIsBuffer: false));

        if (sourceCoord.Layer != 1)
            stages.Add(new LiftMoveStage(hoist.HoistId, 1, accessOnLayer1.Value, null));

        stages.Add(new ConveyorTransferStage(
            conveyorId, _options.ConveyorOutboundFromSegment, _options.ConveyorOutboundToSegment, null));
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
            topology, shuttleId, from, from.Layer, to.Layer, isLoaded, blockedCargoCells);
        if (hoist is null)
            return null;

        if (from != hoist.SourceAccess)
            stages.Add(new ShuttleMoveStage(shuttleId, hoist.SourceAccess, isLoaded));

        stages.Add(new HoistTransferStage(
            shuttleId, hoist.HoistId, from.Layer, to.Layer, hoist.SourceAccess, hoist.TargetAccess));

        if (hoist.TargetAccess != to)
            stages.Add(new ShuttleMoveStage(shuttleId, to, isLoaded));

        return stages;
    }

    private static HoistSelection? SelectHoistForLayer(WcsGridTopology topology, int targetLayer)
    {
        foreach (var lift in topology.GetLifts())
        {
            var access = topology.GetHoistAccess(lift.DeviceId, targetLayer);
            if (access.HasValue)
                return new HoistSelection(lift.DeviceId, access.Value, access.Value, 0);
        }
        return null;
    }

    private static string? ResolveConveyorId(WcsGridTopology topology, string code)
    {
        var conveyors = topology.GetConveyors();
        if (conveyors.Count == 0)
            return null;

        var matched = conveyors.FirstOrDefault(c => string.Equals(c.DeviceId, code, StringComparison.OrdinalIgnoreCase));
        return (matched ?? conveyors[0]).DeviceId;
    }

    private static bool TryResolveTaskOriginCoord(WcsGridTopology topology, TransferTask task, out GridCoord coord)
    {
        if (task.Type == TransferTaskType.Inbound)
        {
            if (topology.TryResolveCode(task.TargetCode, out var target))
            {
                var hoistIds = topology.GetHoistIds();
                if (hoistIds.Count > 0 && topology.GetHoistAccess(hoistIds[0], target.Layer) is GridCoord access)
                {
                    coord = access;
                    return true;
                }
                coord = target;
                return true;
            }
            coord = default;
            return false;
        }

        return topology.TryResolveCode(task.SourceCode, out coord);
    }
}
