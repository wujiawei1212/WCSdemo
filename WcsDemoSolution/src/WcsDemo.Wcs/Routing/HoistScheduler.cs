using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>提升机选型结果（含源层外侧等候格与目标层外侧出梯格）。</summary>
public sealed record HoistSelection(
    string HoistId,
    GridCoord SourceAccess,
    GridCoord SourceWaitingCoord,
    GridCoord TargetAccess,
    GridCoord TargetExitCoord,
    int Score);

/// <summary>多提升机综合选型策略：空闲优先 + 车到源层外侧等候格距离 + 目标层出梯格可达校验 + 轿厢层差。</summary>
public sealed class HoistScheduler
{
    private readonly RoutePlanner _routePlanner;
    private readonly SpaceReservationManager _reservations;
    private readonly DeviceStateStore _stateStore;

    public HoistScheduler(
        RoutePlanner routePlanner,
        SpaceReservationManager reservations,
        DeviceStateStore stateStore)
    {
        _routePlanner = routePlanner;
        _reservations = reservations;
        _stateStore = stateStore;
    }

    public HoistSelection? SelectBestHoist(
        WcsGridTopology topology,
        string shuttleId,
        GridCoord shuttleCoord,
        int sourceLayer,
        int targetLayer,
        bool isLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells,
        GridCoord? targetCoord = null,
        IReadOnlySet<string>? excludeHoistIds = null,
        bool requireFreeAndIdle = false,
        bool requireConflictFreeApproach = false,
        IReadOnlySet<GridCoord>? extraDynamicAvoid = null)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);
        var dynamicAvoid = _reservations.GetOccupiedCellsByOthers(shuttleId);
        var approachDynamicAvoid = requireConflictFreeApproach
            ? _reservations.GetPhysicalCellsByOthers(shuttleId)
            : dynamicAvoid;
        if (extraDynamicAvoid is { Count: > 0 })
        {
            dynamicAvoid.UnionWith(extraDynamicAvoid);
            if (!ReferenceEquals(approachDynamicAvoid, dynamicAvoid))
                approachDynamicAvoid.UnionWith(extraDynamicAvoid);
        }

        HoistSelection? best = null;
        foreach (var lift in topology.GetLifts())
        {
            if (excludeHoistIds is not null && excludeHoistIds.Contains(lift.DeviceId))
                continue;

            var srcAccess = topology.GetHoistAccess(lift.DeviceId, sourceLayer);
            var dstAccess = topology.GetHoistAccess(lift.DeviceId, targetLayer);
            if (!srcAccess.HasValue || !dstAccess.HasValue)
                continue;

            var liftState = _stateStore.TryGet(lift.DeviceId);
            if (liftState is not null && liftState.State is DeviceRunState.Fault or DeviceRunState.Offline)
                continue;

            if (requireFreeAndIdle
                && (!HoistTaskPolicy.CanDispatchLiftMove(
                        LiftTaskKind.EmptyMove, lift.DeviceId, shuttleId, _stateStore, _reservations, out _)
                    || !_reservations.IsHoistShaftFree(lift.DeviceId)))
            {
                continue;
            }

            var sourceWaitCells = topology.GetHoistWaitingCells(lift.DeviceId, sourceLayer);
            var targetExitCells = topology.GetHoistWaitingCells(lift.DeviceId, targetLayer);
            if (sourceWaitCells.Count == 0 || targetExitCells.Count == 0)
                continue;

            // 1. 选择源层最短可达的非 HoistAccess 外侧等候格
            GridCoord? bestWaitCell = null;
            var bestSourceDist = int.MaxValue;
            var bestWaitDynamicPenalty = int.MaxValue;

            foreach (var waitCell in sourceWaitCells)
            {
                if (occupiedStations.Contains(waitCell))
                    continue;
                if (isLoaded && waitCell != shuttleCoord && blockedCargoCells.Contains(waitCell))
                    continue;
                if (requireConflictFreeApproach && waitCell != shuttleCoord && approachDynamicAvoid.Contains(waitCell))
                    continue;

                var pathToWait = _routePlanner.FindPath(
                    topology,
                    shuttleCoord,
                    waitCell,
                    isLoaded,
                    blockedCargoCells,
                    occupiedStations,
                    approachDynamicAvoid,
                    preferConflictFree: true,
                    allowFallbackOnDynamicBlock: !requireConflictFreeApproach,
                    avoidGoalIfDynamicBlocked: requireConflictFreeApproach,
                    allowHoistAccess: false);

                if (pathToWait is null)
                    continue;

                var dist = pathToWait.Count - 1;
                var dynPenalty = dynamicAvoid.Contains(waitCell) ? 1 : 0;
                if (bestWaitCell is null
                    || dist < bestSourceDist
                    || (dist == bestSourceDist && dynPenalty < bestWaitDynamicPenalty))
                {
                    bestWaitCell = waitCell;
                    bestSourceDist = dist;
                    bestWaitDynamicPenalty = dynPenalty;
                }
            }

            if (!bestWaitCell.HasValue)
                continue;

            // 2. 选择目标层可达的外侧出梯格（若传入 targetCoord，则校验 TargetExitCoord -> targetCoord 可达）
            GridCoord? bestExitCell = null;
            var bestTargetDist = int.MaxValue;
            var bestExitDynamicPenalty = int.MaxValue;

            foreach (var exitCell in targetExitCells)
            {
                if (occupiedStations.Contains(exitCell))
                    continue;
                if (isLoaded && (!targetCoord.HasValue || exitCell != targetCoord.Value) && blockedCargoCells.Contains(exitCell))
                    continue;

                var distToTarget = 0;
                if (targetCoord.HasValue)
                {
                    var pathToTarget = _routePlanner.FindPath(
                        topology,
                        exitCell,
                        targetCoord.Value,
                        isLoaded,
                        blockedCargoCells,
                        occupiedStations,
                        dynamicAvoid,
                        preferConflictFree: true,
                        allowFallbackOnDynamicBlock: true,
                        allowHoistAccess: false);

                    if (pathToTarget is null)
                        continue;

                    distToTarget = pathToTarget.Count - 1;
                }

                var dynPenalty = dynamicAvoid.Contains(exitCell) ? 1 : 0;
                if (bestExitCell is null
                    || distToTarget < bestTargetDist
                    || (distToTarget == bestTargetDist && dynPenalty < bestExitDynamicPenalty))
                {
                    bestExitCell = exitCell;
                    bestTargetDist = distToTarget;
                    bestExitDynamicPenalty = dynPenalty;
                }
            }

            if (!bestExitCell.HasValue)
                continue;

            var liftLayer = liftState?.Position?.Layer ?? lift.Layer;
            var layerDiff = Math.Abs(liftLayer - sourceLayer);

            var busyPenalty = 0;
            if (!_reservations.IsHoistCabinFree(lift.DeviceId, shuttleId))
                busyPenalty += 500;
            if (liftState is { State: DeviceRunState.Busy })
                busyPenalty += 200;
            if (liftState is { IsLoaded: true })
                busyPenalty += 300;

            var score = busyPenalty + bestSourceDist + bestTargetDist + layerDiff * 2;
            if (best is null || score < best.Score)
            {
                best = new HoistSelection(
                    lift.DeviceId,
                    srcAccess.Value,
                    bestWaitCell.Value,
                    dstAccess.Value,
                    bestExitCell.Value,
                    score);
            }
        }

        return best;
    }
}
