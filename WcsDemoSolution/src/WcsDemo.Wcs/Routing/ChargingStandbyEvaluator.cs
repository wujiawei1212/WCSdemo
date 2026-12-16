using WcsDemo.Domain.Layout;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>
/// 穿梭车充满离桩待命格安全评估器：
/// 在选择离桩目标格（Buffer / Aisle）时，校验从充电桩到目标格自身可达，
/// 并模拟穿梭车停靠于该格后是否会使本层充电桩对外部锚点（提升机、其他同层穿梭车、输送线、库位）不可达。
/// </summary>
public static class ChargingStandbyEvaluator
{
    private static readonly IReadOnlySet<GridCoord> EmptyCoords = new HashSet<GridCoord>();

    private sealed record StationReachability(
        int ReachableHoistCount,
        int ReachableOtherShuttleCount,
        int ReachableConveyorCount,
        int ReachableLocationCount,
        int ReachableFreeCellCount);

    private readonly record struct CandidateEvaluation(
        int Tier,
        int PreservedAnchors,
        int PreservedLocations,
        int PreservedFreeCells);

    private readonly record struct CandidateRank(
        int Tier,
        int PreservedAnchors,
        int PreservedLocations,
        int PreservedFreeCells,
        int KindRank,
        int Distance,
        int Row,
        int Column)
    {
        public bool IsBetterThan(CandidateRank other)
        {
            if (Tier != other.Tier)
                return Tier < other.Tier;

            // 当存在可达性退化（Tier > 0）时，优先保留更多外部锚点、库位与自由可达空间，避免进一步锁死通道
            if (Tier > 0)
            {
                if (PreservedAnchors != other.PreservedAnchors)
                    return PreservedAnchors > other.PreservedAnchors;
                if (PreservedLocations != other.PreservedLocations)
                    return PreservedLocations > other.PreservedLocations;
                if (PreservedFreeCells != other.PreservedFreeCells)
                    return PreservedFreeCells > other.PreservedFreeCells;
            }

            if (KindRank != other.KindRank)
                return KindRank < other.KindRank;
            if (Distance != other.Distance)
                return Distance < other.Distance;
            if (Row != other.Row)
                return Row < other.Row;
            return Column < other.Column;
        }
    }

    /// <summary>
    /// 从当前层待命格候选中筛选满足硬底线且可达性退化最小的离桩安全待命格。
    /// </summary>
    /// <remarks>
    /// 评估优先级：Tier 0（完全保持主设施与全部库位可达，且不占唯一提升机外侧等候格）&gt;
    /// Tier 1（保持提升机/他车/输送线及至少一个库位可达）&gt;
    /// Tier 2（仅满足防孤岛硬底线，按保留锚点/库位/自由空间数择优）。
    /// </remarks>
    public static GridCoord? SelectSafeStandbyCoord(
        WcsGridTopology topology,
        RoutePlanner routePlanner,
        GridCoord stationCoord,
        IReadOnlySet<GridCoord> occupiedCellsByOthers,
        IReadOnlySet<GridCoord> physicalCellsByOthers,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlySet<GridCoord> claimedStandbyThisTick,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(routePlanner);
        ArgumentNullException.ThrowIfNull(occupiedCellsByOthers);
        ArgumentNullException.ThrowIfNull(physicalCellsByOthers);
        ArgumentNullException.ThrowIfNull(occupiedChargingStationsByOthers);
        ArgumentNullException.ThrowIfNull(claimedStandbyThisTick);
        ArgumentNullException.ThrowIfNull(otherShuttlesOnSameLayer);

        var layer = stationCoord.Layer;
        var candidates = topology.FindStandbyCells(layer, stationCoord);
        if (candidates.Count == 0)
            return null;

        var layerCells = topology.GetCellsOnLayer(layer);
        var locationCoords = layerCells
            .Where(c => c.Kind == GridCellKind.Location)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column))
            .ToHashSet();

        var conveyorCoords = topology.GetConveyors()
            .Where(c => c.Layer == layer)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column))
            .ToHashSet();

        var hoistWaitingGroups = new List<IReadOnlyList<GridCoord>>();
        var soleHoistWaitingCells = new HashSet<GridCoord>();
        foreach (var hoistId in topology.GetHoistIds())
        {
            var waiting = topology.GetHoistWaitingCells(hoistId, layer);
            if (waiting.Count == 0)
                continue;

            hoistWaitingGroups.Add(waiting);
            if (waiting.Count == 1)
                soleHoistWaitingCells.Add(waiting[0]);
        }

        // 本层需保护的充电桩集合：必含当前离桩充电桩，以及本层其他充电桩
        var stationsToProtect = topology.GetChargingStations(layer)
            .Select(s => new GridCoord(s.Layer, s.Row, s.Column))
            .Distinct()
            .ToList();
        if (!stationsToProtect.Contains(stationCoord))
            stationsToProtect.Insert(0, stationCoord);

        var reachDynamicAvoid = new HashSet<GridCoord>(physicalCellsByOthers);
        reachDynamicAvoid.UnionWith(claimedStandbyThisTick);

        // 预计算放上候选格之前的各充电桩可达基准（基于当前已有他车物理占位与已申领待命格）
        var baselineByStation = new Dictionary<GridCoord, StationReachability>(stationsToProtect.Count);
        foreach (var s in stationsToProtect)
        {
            var preBlocked = BuildBlockedSet(
                s,
                candidate: null,
                physicalCellsByOthers,
                claimedStandbyThisTick,
                occupiedChargingStationsByOthers);
            baselineByStation[s] = EvaluateStationReachability(
                topology,
                s,
                preBlocked,
                hoistWaitingGroups,
                otherShuttlesOnSameLayer,
                conveyorCoords,
                locationCoords);
        }

        GridCoord? bestCoord = null;
        CandidateRank bestRank = default;

        foreach (var candidate in candidates)
        {
            if (candidate == stationCoord)
                continue;
            if (occupiedCellsByOthers.Contains(candidate) || claimedStandbyThisTick.Contains(candidate))
                continue;

            // 1. 从充电桩到候选待命格当前必须空载无物理阻挡可达
            var path = routePlanner.FindPath(
                topology,
                stationCoord,
                candidate,
                isLoaded: false,
                EmptyCoords,
                occupiedChargingStationsByOthers,
                reachDynamicAvoid,
                preferConflictFree: true,
                allowFallbackOnDynamicBlock: false,
                avoidGoalIfDynamicBlocked: true,
                allowHoistAccess: false);
            if (path is null || path.Count < 2)
                continue;

            // 2. 模拟本车停靠 candidate 后，评估本层各充电桩的可达性退化程度
            var evaluation = EvaluateCandidate(
                topology,
                stationCoord,
                candidate,
                stationsToProtect,
                baselineByStation,
                physicalCellsByOthers,
                claimedStandbyThisTick,
                occupiedChargingStationsByOthers,
                hoistWaitingGroups,
                soleHoistWaitingCells,
                otherShuttlesOnSameLayer,
                conveyorCoords,
                locationCoords);

            if (!evaluation.HasValue)
                continue;

            var kindRank = topology.TryGetCell(candidate, out var cell) && cell.Kind == GridCellKind.Buffer ? 0 : 1;
            var distance = path.Count - 1;
            var rank = new CandidateRank(
                evaluation.Value.Tier,
                evaluation.Value.PreservedAnchors,
                evaluation.Value.PreservedLocations,
                evaluation.Value.PreservedFreeCells,
                kindRank,
                distance,
                candidate.Row,
                candidate.Column);

            if (bestCoord is null || rank.IsBetterThan(bestRank))
            {
                bestCoord = candidate;
                bestRank = rank;
            }
        }

        return bestCoord;
    }

    private static CandidateEvaluation? EvaluateCandidate(
        WcsGridTopology topology,
        GridCoord currentStation,
        GridCoord candidate,
        IReadOnlyList<GridCoord> stationsToProtect,
        IReadOnlyDictionary<GridCoord, StationReachability> baselineByStation,
        IReadOnlySet<GridCoord> physicalCellsByOthers,
        IReadOnlySet<GridCoord> claimedStandbyThisTick,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlyList<IReadOnlyList<GridCoord>> hoistWaitingGroups,
        IReadOnlySet<GridCoord> soleHoistWaitingCells,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer,
        IReadOnlySet<GridCoord> conveyorCoords,
        IReadOnlySet<GridCoord> locationCoords)
    {
        // 若候选格是某台提升机唯一外侧等候格，直接将其降出理想档（Tier 0/1），避免阻塞唯一乘梯入口
        var allIdeal = !soleHoistWaitingCells.Contains(candidate);
        var allPrimaryPreserved = !soleHoistWaitingCells.Contains(candidate);
        var preservedAnchors = 0;
        var preservedLocations = 0;
        var preservedFreeCells = 0;

        foreach (var station in stationsToProtect)
        {
            var before = baselineByStation[station];
            var blocked = BuildBlockedSet(
                station,
                candidate,
                physicalCellsByOthers,
                claimedStandbyThisTick,
                occupiedChargingStationsByOthers);

            var after = EvaluateStationReachability(
                topology,
                station,
                blocked,
                hoistWaitingGroups,
                otherShuttlesOnSameLayer,
                conveyorCoords,
                locationCoords);

            var hadAnyExternalAnchor = before.ReachableHoistCount > 0
                || before.ReachableOtherShuttleCount > 0
                || before.ReachableConveyorCount > 0
                || before.ReachableLocationCount > 0;

            var hasAnyExternalAnchorAfter = after.ReachableHoistCount > 0
                || after.ReachableOtherShuttleCount > 0
                || after.ReachableConveyorCount > 0
                || after.ReachableLocationCount > 0;

            // 硬底线 1：不得令原本对外可达的充电桩被封死成孤岛
            if (hadAnyExternalAnchor && !hasAnyExternalAnchorAfter)
                return null;

            // 硬底线 2：原本有 >= 3 个自由可达格（除桩与候选外还有余格），不得将桩封死至仅剩桩自身（0 个自由出口）
            if (before.ReachableFreeCellCount >= 3 && after.ReachableFreeCellCount <= 1)
                return null;

            // 硬底线 3：针对当前离桩充电桩，原本有提升机或同层其他穿梭车可达时，绝不可全部截断
            if (station == currentStation)
            {
                if (before.ReachableHoistCount > 0 && after.ReachableHoistCount == 0)
                    return null;
                if (before.ReachableOtherShuttleCount > 0 && after.ReachableOtherShuttleCount == 0)
                    return null;
            }

            var preservesAllPrimary = after.ReachableHoistCount >= before.ReachableHoistCount
                && after.ReachableOtherShuttleCount >= before.ReachableOtherShuttleCount
                && after.ReachableConveyorCount >= before.ReachableConveyorCount
                && (before.ReachableLocationCount == 0 || after.ReachableLocationCount > 0);

            var preservesAllLocations = after.ReachableLocationCount >= before.ReachableLocationCount;

            if (!preservesAllPrimary)
                allPrimaryPreserved = false;
            if (!preservesAllPrimary || !preservesAllLocations)
                allIdeal = false;

            preservedAnchors += after.ReachableHoistCount + after.ReachableOtherShuttleCount + after.ReachableConveyorCount;
            preservedLocations += after.ReachableLocationCount;
            preservedFreeCells += after.ReachableFreeCellCount;
        }

        var tier = allIdeal ? 0 : (allPrimaryPreserved ? 1 : 2);
        return new CandidateEvaluation(tier, preservedAnchors, preservedLocations, preservedFreeCells);
    }

    private static HashSet<GridCoord> BuildBlockedSet(
        GridCoord station,
        GridCoord? candidate,
        IReadOnlySet<GridCoord> physicalCellsByOthers,
        IReadOnlySet<GridCoord> claimedStandbyThisTick,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers)
    {
        var blocked = new HashSet<GridCoord>(physicalCellsByOthers);
        blocked.UnionWith(claimedStandbyThisTick);
        blocked.UnionWith(occupiedChargingStationsByOthers);
        if (candidate.HasValue)
            blocked.Add(candidate.Value);
        // 充电桩自身作为 BFS 起点不视为阻挡
        blocked.Remove(station);
        return blocked;
    }

    private static StationReachability EvaluateStationReachability(
        WcsGridTopology topology,
        GridCoord station,
        IReadOnlySet<GridCoord> blocked,
        IReadOnlyList<IReadOnlyList<GridCoord>> hoistWaitingGroups,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer,
        IReadOnlySet<GridCoord> conveyorCoords,
        IReadOnlySet<GridCoord> locationCoords)
    {
        var freeReachable = new HashSet<GridCoord> { station };
        var adjacentToReachable = new HashSet<GridCoord>();
        var queue = new Queue<GridCoord>();
        queue.Enqueue(station);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in topology.GetNeighbors(current))
            {
                if (topology.IsHoistAccess(next))
                    continue;

                if (blocked.Contains(next))
                {
                    // 被占位格虽不可穿越，但记录其与可达自由空间相邻，用于判定车/输送线是否仍可接驳
                    adjacentToReachable.Add(next);
                    continue;
                }

                if (freeReachable.Add(next))
                    queue.Enqueue(next);
            }
        }

        var reachableHoists = 0;
        foreach (var waitingGroup in hoistWaitingGroups)
        {
            if (waitingGroup.Any(w => freeReachable.Contains(w)))
                reachableHoists++;
        }

        var reachableOtherShuttles = 0;
        foreach (var otherShuttlePos in otherShuttlesOnSameLayer)
        {
            if (otherShuttlePos == station)
                continue;
            if (freeReachable.Contains(otherShuttlePos) || adjacentToReachable.Contains(otherShuttlePos))
                reachableOtherShuttles++;
        }

        var reachableConveyors = 0;
        foreach (var conv in conveyorCoords)
        {
            if (freeReachable.Contains(conv) || adjacentToReachable.Contains(conv))
                reachableConveyors++;
        }

        var reachableLocations = 0;
        foreach (var loc in locationCoords)
        {
            if (freeReachable.Contains(loc))
                reachableLocations++;
        }

        return new StationReachability(
            reachableHoists,
            reachableOtherShuttles,
            reachableConveyors,
            reachableLocations,
            freeReachable.Count);
    }
}
