using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>提升机选型结果。</summary>
public sealed record HoistSelection(
    string HoistId,
    GridCoord SourceAccess,
    GridCoord TargetAccess,
    int Score);

/// <summary>多提升机综合选型策略：空闲优先 + 车到井道口 BFS 距离 + 轿厢层差。</summary>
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
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);
        var dynamicAvoid = _reservations.GetOccupiedCellsByOthers(shuttleId);

        HoistSelection? best = null;
        foreach (var lift in topology.GetLifts())
        {
            var srcAccess = topology.GetHoistAccess(lift.DeviceId, sourceLayer);
            var dstAccess = topology.GetHoistAccess(lift.DeviceId, targetLayer);
            if (!srcAccess.HasValue || !dstAccess.HasValue)
                continue;

            var liftState = _stateStore.TryGet(lift.DeviceId);
            if (liftState is not null && liftState.State is DeviceRunState.Fault or DeviceRunState.Offline)
                continue;

            var pathToHoist = _routePlanner.FindPath(
                topology,
                shuttleCoord,
                srcAccess.Value,
                isLoaded,
                blockedCargoCells,
                occupiedStations,
                dynamicAvoid,
                preferConflictFree: true,
                allowFallbackOnDynamicBlock: true);

            if (pathToHoist is null)
                continue;

            var distance = pathToHoist.Count - 1;
            var liftLayer = liftState?.Position?.Layer ?? lift.Layer;
            var layerDiff = Math.Abs(liftLayer - sourceLayer);

            var busyPenalty = 0;
            if (!_reservations.IsHoistCabinFree(lift.DeviceId, shuttleId))
                busyPenalty += 500;
            if (liftState is { State: DeviceRunState.Busy })
                busyPenalty += 200;

            var score = busyPenalty + distance + layerDiff * 2;
            if (best is null || score < best.Score)
                best = new HoistSelection(lift.DeviceId, srcAccess.Value, dstAccess.Value, score);
        }

        return best;
    }
}
