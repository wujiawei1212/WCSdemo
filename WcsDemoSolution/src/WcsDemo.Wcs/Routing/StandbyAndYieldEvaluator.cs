using WcsDemo.Domain.Layout;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>
/// 统一安全离输送线与空闲车让道连通性评估器：
/// 在选择离输送线待命格或空闲车让道目标格时，校验自身可达性，
/// 并模拟本车停靠候选格后是否会孤立本层输送线、充电桩或提升机进出通道。
/// </summary>
public static class StandbyAndYieldEvaluator
{
    private static readonly IReadOnlySet<GridCoord> EmptyCoords = new HashSet<GridCoord>();

    /// <summary>同层设施与保护上下文（单次评估预提取，避免在候选循环中重复遍历拓扑）。</summary>
    private sealed class LayerProtectionContext
    {
        public required HashSet<GridCoord> LocationCoords { get; init; }
        public required HashSet<GridCoord> ConveyorCoords { get; init; }
        public required HashSet<GridCoord> ChargingStationCoords { get; init; }
        public required List<IReadOnlyList<GridCoord>> HoistWaitingGroups { get; init; }
        public required HashSet<GridCoord> AllHoistWaitingCells { get; init; }
        public required HashSet<GridCoord> SoleHoistWaitingCells { get; init; }

        public static LayerProtectionContext Build(WcsGridTopology topology, int layer)
        {
            var layerCells = topology.GetCellsOnLayer(layer);

            var locationCoords = layerCells
                .Where(c => c.Kind == GridCellKind.Location)
                .Select(c => new GridCoord(c.Layer, c.Row, c.Column))
                .ToHashSet();

            var conveyorCoords = topology.GetConveyors()
                .Where(c => c.Layer == layer)
                .Select(c => new GridCoord(c.Layer, c.Row, c.Column))
                .ToHashSet();
            foreach (var cell in layerCells)
            {
                if (cell.Kind == GridCellKind.Conveyor)
                    conveyorCoords.Add(new GridCoord(cell.Layer, cell.Row, cell.Column));
            }

            var chargingStationCoords = topology.GetChargingStations(layer)
                .Select(s => new GridCoord(s.Layer, s.Row, s.Column))
                .ToHashSet();

            var hoistWaitingGroups = new List<IReadOnlyList<GridCoord>>();
            var allHoistWaitingCells = new HashSet<GridCoord>();
            var soleHoistWaitingCells = new HashSet<GridCoord>();

            foreach (var hoistId in topology.GetHoistIds())
            {
                var waiting = topology.GetHoistWaitingCells(hoistId, layer);
                if (waiting.Count == 0)
                    continue;

                hoistWaitingGroups.Add(waiting);
                foreach (var w in waiting)
                    allHoistWaitingCells.Add(w);
                if (waiting.Count == 1)
                    soleHoistWaitingCells.Add(waiting[0]);
            }

            return new LayerProtectionContext
            {
                LocationCoords = locationCoords,
                ConveyorCoords = conveyorCoords,
                ChargingStationCoords = chargingStationCoords,
                HoistWaitingGroups = hoistWaitingGroups,
                AllHoistWaitingCells = allHoistWaitingCells,
                SoleHoistWaitingCells = soleHoistWaitingCells,
            };
        }
    }

    private sealed record AnchorReachability(
        int ReachableHoistCount,
        int ReachableOtherShuttleCount,
        int ReachableConveyorCount,
        int ReachableStationCount,
        int ReachableLocationCount,
        int ReachableFreeCellCount,
        int EffectiveStartCount);

    private readonly record struct FacilityProtectionResult(
        bool Passed,
        bool PreservesAllPrimary,
        bool PreservesAllLocations,
        int PreservedAnchors,
        int PreservedLocations,
        int PreservedFreeCells);

    private readonly record struct CandidateEvaluation(
        int Tier,
        int PreservedAnchors,
        int PreservedLocations,
        int PreservedFreeCells);

    private readonly record struct ConveyorStandbyRank(
        int Tier,
        int PreservedAnchors,
        int PreservedLocations,
        int PreservedFreeCells,
        int CargoPenalty,
        int KindRank,
        int Distance,
        int Row,
        int Column)
    {
        public bool IsBetterThan(ConveyorStandbyRank other)
        {
            if (Tier != other.Tier)
                return Tier < other.Tier;

            // 当存在可达性退化（Tier > 0）时，优先保留更多外部锚点、库位与自由可达空间
            if (Tier > 0)
            {
                if (PreservedAnchors != other.PreservedAnchors)
                    return PreservedAnchors > other.PreservedAnchors;
                if (PreservedLocations != other.PreservedLocations)
                    return PreservedLocations > other.PreservedLocations;
                if (PreservedFreeCells != other.PreservedFreeCells)
                    return PreservedFreeCells > other.PreservedFreeCells;
            }

            if (CargoPenalty != other.CargoPenalty)
                return CargoPenalty < other.CargoPenalty;
            if (KindRank != other.KindRank)
                return KindRank < other.KindRank;
            if (Distance != other.Distance)
                return Distance < other.Distance;
            if (Row != other.Row)
                return Row < other.Row;
            return Column < other.Column;
        }
    }

    private readonly record struct YieldCandidateRank(
        int UnblockRank,
        int Tier,
        int PreservedAnchors,
        int PreservedLocations,
        int PreservedFreeCells,
        int CellKindRank,
        int Distance,
        int Row,
        int Column)
    {
        public bool IsBetterThan(YieldCandidateRank other)
        {
            if (UnblockRank != other.UnblockRank)
                return UnblockRank < other.UnblockRank;
            if (Tier != other.Tier)
                return Tier < other.Tier;

            // 当存在可达性退化（Tier > 0）时，优先保留更多外部锚点、库位与自由可达空间
            if (Tier > 0)
            {
                if (PreservedAnchors != other.PreservedAnchors)
                    return PreservedAnchors > other.PreservedAnchors;
                if (PreservedLocations != other.PreservedLocations)
                    return PreservedLocations > other.PreservedLocations;
                if (PreservedFreeCells != other.PreservedFreeCells)
                    return PreservedFreeCells > other.PreservedFreeCells;
            }

            if (CellKindRank != other.CellKindRank)
                return CellKindRank < other.CellKindRank;
            if (Distance != other.Distance)
                return Distance < other.Distance;
            if (Row != other.Row)
                return Row < other.Row;
            return Column < other.Column;
        }
    }

    /// <summary>
    /// 为即将离开输送线的空闲穿梭车选择安全的同层待命格（Buffer / Aisle），
    /// 同时保护本层全部输送线与全部充电桩不被封死，并优先避让暂存货物与提升机唯一入口。
    /// </summary>
    public static GridCoord? SelectSafeConveyorStandbyCoord(
        WcsGridTopology topology,
        RoutePlanner routePlanner,
        GridCoord conveyorCoord,
        IReadOnlySet<GridCoord> occupiedCellsByOthers,
        IReadOnlySet<GridCoord> physicalCellsByOthers,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlySet<GridCoord> occupiedConveyorsByOthers,
        IReadOnlySet<GridCoord> claimedStandbyThisTick,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(routePlanner);
        ArgumentNullException.ThrowIfNull(occupiedCellsByOthers);
        ArgumentNullException.ThrowIfNull(physicalCellsByOthers);
        ArgumentNullException.ThrowIfNull(occupiedChargingStationsByOthers);
        ArgumentNullException.ThrowIfNull(occupiedConveyorsByOthers);
        ArgumentNullException.ThrowIfNull(claimedStandbyThisTick);
        ArgumentNullException.ThrowIfNull(otherShuttlesOnSameLayer);
        ArgumentNullException.ThrowIfNull(blockedCargoCells);

        var layer = conveyorCoord.Layer;
        var candidates = topology.FindStandbyCells(layer, conveyorCoord);
        if (candidates.Count == 0)
            return null;

        var context = LayerProtectionContext.Build(topology, layer);

        // 本层需保护设施集合：全部输送线（含当前离场输送线）+ 全部充电桩
        var protectedAnchors = new List<GridCoord>(context.ConveyorCoords.Count + context.ChargingStationCoords.Count + 1);
        var seenAnchors = new HashSet<GridCoord>();
        if (seenAnchors.Add(conveyorCoord))
            protectedAnchors.Add(conveyorCoord);
        foreach (var conv in context.ConveyorCoords)
        {
            if (seenAnchors.Add(conv))
                protectedAnchors.Add(conv);
        }
        foreach (var station in context.ChargingStationCoords)
        {
            if (seenAnchors.Add(station))
                protectedAnchors.Add(station);
        }

        // 自身离场寻路避让集：他车物理占位 ∪ 本轮已申领待命格 ∪ (他车占用输送线 \ {conveyorCoord})
        var reachDynamicAvoid = new HashSet<GridCoord>(physicalCellsByOthers);
        reachDynamicAvoid.UnionWith(claimedStandbyThisTick);
        reachDynamicAvoid.UnionWith(occupiedConveyorsByOthers);
        reachDynamicAvoid.Remove(conveyorCoord);

        // 预计算停靠候选格之前的各保护设施基准可达状态
        var baselineByAnchor = new Dictionary<GridCoord, AnchorReachability>(protectedAnchors.Count);
        foreach (var anchor in protectedAnchors)
        {
            var preBlocked = BuildConveyorStandbyBlockedSet(
                anchor,
                conveyorCoord,
                candidate: null,
                physicalCellsByOthers,
                claimedStandbyThisTick,
                occupiedChargingStationsByOthers,
                occupiedConveyorsByOthers);
            baselineByAnchor[anchor] = EvaluateAnchorReachability(
                topology,
                anchor,
                preBlocked,
                context,
                otherShuttlesOnSameLayer);
        }

        GridCoord? bestCoord = null;
        ConveyorStandbyRank bestRank = default;

        foreach (var candidate in candidates)
        {
            if (candidate == conveyorCoord)
                continue;
            if (occupiedCellsByOthers.Contains(candidate)
                || claimedStandbyThisTick.Contains(candidate)
                || occupiedConveyorsByOthers.Contains(candidate))
                continue;

            // 1. 校验本车从输送线到候选待命格当前空载无冲突可达
            var path = routePlanner.FindPath(
                topology,
                conveyorCoord,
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

            // 2. 模拟本车停靠 candidate 后，校验本层全部输送线与充电桩的可达性保护底线
            var evaluation = EvaluateConveyorStandbyCandidate(
                topology,
                conveyorCoord,
                candidate,
                protectedAnchors,
                baselineByAnchor,
                physicalCellsByOthers,
                claimedStandbyThisTick,
                occupiedChargingStationsByOthers,
                occupiedConveyorsByOthers,
                context,
                otherShuttlesOnSameLayer);
            if (!evaluation.HasValue)
                continue;

            var cargoPenalty = blockedCargoCells.Contains(candidate) ? 1 : 0;
            var kindRank = topology.TryGetCell(candidate, out var cell) && cell.Kind == GridCellKind.Buffer ? 0 : 1;
            var distance = path.Count - 1;
            var rank = new ConveyorStandbyRank(
                evaluation.Value.Tier,
                evaluation.Value.PreservedAnchors,
                evaluation.Value.PreservedLocations,
                evaluation.Value.PreservedFreeCells,
                cargoPenalty,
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

    /// <summary>
    /// 为阻挡任务车路径的空闲穿梭车选择安全的同层让道目标格：
    /// 严格排除被堵任务路径、提升机井道与全部提升机外侧等候格、输送线、充电桩与他车占位，
    /// 同时保证移走并停靠目标格后不会孤立任何输送线、充电桩或提升机进出通道，并优先打通被堵车完整路径。
    /// </summary>
    public static GridCoord? SelectSafeYieldCoord(
        WcsGridTopology topology,
        RoutePlanner routePlanner,
        GridCoord blockerCoord,
        GridCoord blockedShuttleCoord,
        GridCoord blockedTaskTarget,
        bool blockedTaskIsLoaded,
        IReadOnlySet<GridCoord> blockedTaskPathCells,
        IReadOnlySet<GridCoord> occupiedCellsByOthersOfBlocker,
        IReadOnlySet<GridCoord> physicalCellsByOthersOfBlocker,
        IReadOnlySet<GridCoord> physicalCellsByOthersOfBlockedShuttle,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlySet<GridCoord> occupiedConveyors,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(routePlanner);
        ArgumentNullException.ThrowIfNull(blockedTaskPathCells);
        ArgumentNullException.ThrowIfNull(occupiedCellsByOthersOfBlocker);
        ArgumentNullException.ThrowIfNull(physicalCellsByOthersOfBlocker);
        ArgumentNullException.ThrowIfNull(physicalCellsByOthersOfBlockedShuttle);
        ArgumentNullException.ThrowIfNull(occupiedChargingStationsByOthers);
        ArgumentNullException.ThrowIfNull(occupiedConveyors);
        ArgumentNullException.ThrowIfNull(otherShuttlesOnSameLayer);
        ArgumentNullException.ThrowIfNull(blockedCargoCells);

        var layer = blockerCoord.Layer;
        var layerCells = topology.GetCellsOnLayer(layer);
        if (layerCells.Count == 0)
            return null;

        var context = LayerProtectionContext.Build(topology, layer);

        // 本层需保护的固定点设施：全部输送线 + 全部充电桩
        var protectedSingleAnchors = new List<GridCoord>(context.ConveyorCoords.Count + context.ChargingStationCoords.Count);
        var seenAnchors = new HashSet<GridCoord>();
        foreach (var conv in context.ConveyorCoords)
        {
            if (seenAnchors.Add(conv))
                protectedSingleAnchors.Add(conv);
        }
        foreach (var station in context.ChargingStationCoords)
        {
            if (seenAnchors.Add(station))
                protectedSingleAnchors.Add(station);
        }

        // 基线按移走 blockerCoord 后的真实畅通态计算（单锚点设施 + 全部提升机外侧等候格群）
        var baselineByAnchor = new Dictionary<GridCoord, AnchorReachability>(protectedSingleAnchors.Count);
        foreach (var anchor in protectedSingleAnchors)
        {
            var preBlocked = BuildYieldBlockedSet(
                anchor,
                candidate: null,
                blockerCoord,
                physicalCellsByOthersOfBlocker,
                occupiedChargingStationsByOthers,
                occupiedConveyors);
            baselineByAnchor[anchor] = EvaluateAnchorReachability(
                topology,
                anchor,
                preBlocked,
                context,
                otherShuttlesOnSameLayer,
                excludeShuttleCoord: blockerCoord);
        }

        var baselineByHoistIndex = new AnchorReachability[context.HoistWaitingGroups.Count];
        for (var i = 0; i < context.HoistWaitingGroups.Count; i++)
        {
            var hoistBaseBlocked = BuildYieldHoistBlockedSet(
                context.HoistWaitingGroups[i],
                candidate: null,
                blockerCoord,
                physicalCellsByOthersOfBlocker,
                occupiedChargingStationsByOthers,
                occupiedConveyors);
            baselineByHoistIndex[i] = EvaluateMultiSourceReachability(
                topology,
                context.HoistWaitingGroups[i],
                hoistBaseBlocked,
                context,
                otherShuttlesOnSameLayer,
                selfHoistGroupIndex: i,
                excludeShuttleCoord: blockerCoord);
        }

        // 挡路车自身寻路避让集：physicalCellsByOthersOfBlocker ∪ occupiedConveyors ∪ { blockedShuttleCoord }
        var reachDynamicAvoid = new HashSet<GridCoord>(physicalCellsByOthersOfBlocker);
        reachDynamicAvoid.UnionWith(occupiedConveyors);
        reachDynamicAvoid.Add(blockedShuttleCoord);
        reachDynamicAvoid.Remove(blockerCoord);

        GridCoord? bestCoord = null;
        YieldCandidateRank bestRank = default;

        foreach (var cell in layerCells)
        {
            var candidate = new GridCoord(cell.Layer, cell.Row, cell.Column);

            // 严格硬过滤：禁止停在原位、被堵车路径、提升机井道/等候格、输送线、充电桩与他车占位
            if (candidate == blockerCoord || candidate == blockedShuttleCoord)
                continue;
            if (blockedTaskPathCells.Contains(candidate))
                continue;
            if (cell.Kind is GridCellKind.HoistAccess or GridCellKind.Conveyor or GridCellKind.ChargingStation)
                continue;
            if (topology.IsChargingStation(candidate) || topology.TryGetConveyorAt(candidate) is not null)
                continue;
            if (context.AllHoistWaitingCells.Contains(candidate))
                continue;
            if (occupiedCellsByOthersOfBlocker.Contains(candidate)
                || occupiedChargingStationsByOthers.Contains(candidate)
                || occupiedConveyors.Contains(candidate))
                continue;

            // 1. 校验挡路车自身可空载无冲突到达 candidate
            var path = routePlanner.FindPath(
                topology,
                blockerCoord,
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

            // 2. 校验停靠 candidate 后，本层全部输送线、充电桩与提升机均不突破连通性底线
            var evaluation = EvaluateYieldCandidate(
                topology,
                blockerCoord,
                candidate,
                protectedSingleAnchors,
                baselineByAnchor,
                baselineByHoistIndex,
                physicalCellsByOthersOfBlocker,
                occupiedChargingStationsByOthers,
                occupiedConveyors,
                context,
                otherShuttlesOnSameLayer);
            if (!evaluation.HasValue)
                continue;

            // 3. 评估挡路车移至 candidate 后是否彻底打通被堵车到目标点的完整路径
            // （构建让道后推演物理占位快照：移除挡路车原位并放入 candidate，仅当完整打通时记 unblockRank=0）
            var physicalAfterYield = new HashSet<GridCoord>(physicalCellsByOthersOfBlockedShuttle);
            foreach (var conv in occupiedConveyors)
            {
                if (conv != blockedTaskTarget && conv != blockerCoord)
                    physicalAfterYield.Add(conv);
            }
            physicalAfterYield.Remove(blockerCoord);
            physicalAfterYield.Add(candidate);

            var unblockedPath = routePlanner.FindPath(
                topology,
                blockedShuttleCoord,
                blockedTaskTarget,
                blockedTaskIsLoaded,
                blockedCargoCells,
                occupiedChargingStationsByOthers,
                physicalAfterYield,
                preferConflictFree: true,
                allowFallbackOnDynamicBlock: false,
                avoidGoalIfDynamicBlocked: true,
                allowHoistAccess: false);
            var unblockRank = unblockedPath is { Count: > 0 } ? 0 : 1;

            var isCargoOccupied = blockedCargoCells.Contains(candidate);
            var cellKindRank = cell.Kind switch
            {
                GridCellKind.Buffer when !isCargoOccupied => 0,
                GridCellKind.Aisle when !isCargoOccupied => 1,
                GridCellKind.Location when !isCargoOccupied => 2,
                _ => 3,
            };

            var distance = path.Count - 1;
            var rank = new YieldCandidateRank(
                unblockRank,
                evaluation.Value.Tier,
                evaluation.Value.PreservedAnchors,
                evaluation.Value.PreservedLocations,
                evaluation.Value.PreservedFreeCells,
                cellKindRank,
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

    private static CandidateEvaluation? EvaluateConveyorStandbyCandidate(
        WcsGridTopology topology,
        GridCoord departingConveyor,
        GridCoord candidate,
        IReadOnlyList<GridCoord> protectedAnchors,
        IReadOnlyDictionary<GridCoord, AnchorReachability> baselineByAnchor,
        IReadOnlySet<GridCoord> physicalCellsByOthers,
        IReadOnlySet<GridCoord> claimedStandbyThisTick,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlySet<GridCoord> occupiedConveyorsByOthers,
        LayerProtectionContext context,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer)
    {
        // 若候选格恰好是某台提升机唯一外侧等候格，则降级 Tier，避免优先占用提升机唯一出入口
        var allIdeal = !context.SoleHoistWaitingCells.Contains(candidate);
        var allPrimaryPreserved = !context.SoleHoistWaitingCells.Contains(candidate);
        var preservedAnchors = 0;
        var preservedLocations = 0;
        var preservedFreeCells = 0;

        foreach (var anchor in protectedAnchors)
        {
            var before = baselineByAnchor[anchor];
            var blocked = BuildConveyorStandbyBlockedSet(
                anchor,
                departingConveyor,
                candidate,
                physicalCellsByOthers,
                claimedStandbyThisTick,
                occupiedChargingStationsByOthers,
                occupiedConveyorsByOthers);
            var after = EvaluateAnchorReachability(
                topology,
                anchor,
                blocked,
                context,
                otherShuttlesOnSameLayer);

            var protection = EvaluateFacilityProtection(
                before,
                after,
                isPrimaryDepartingAnchor: anchor == departingConveyor);
            if (!protection.Passed)
                return null;

            if (!protection.PreservesAllPrimary)
                allPrimaryPreserved = false;
            if (!protection.PreservesAllPrimary || !protection.PreservesAllLocations)
                allIdeal = false;

            preservedAnchors += protection.PreservedAnchors;
            preservedLocations += protection.PreservedLocations;
            preservedFreeCells += protection.PreservedFreeCells;
        }

        var tier = allIdeal ? 0 : (allPrimaryPreserved ? 1 : 2);
        return new CandidateEvaluation(tier, preservedAnchors, preservedLocations, preservedFreeCells);
    }

    private static CandidateEvaluation? EvaluateYieldCandidate(
        WcsGridTopology topology,
        GridCoord blockerCoord,
        GridCoord candidate,
        IReadOnlyList<GridCoord> protectedSingleAnchors,
        IReadOnlyDictionary<GridCoord, AnchorReachability> baselineByAnchor,
        IReadOnlyList<AnchorReachability> baselineByHoistIndex,
        IReadOnlySet<GridCoord> physicalCellsByOthersOfBlocker,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlySet<GridCoord> occupiedConveyors,
        LayerProtectionContext context,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer)
    {
        var allIdeal = true;
        var allPrimaryPreserved = true;
        var preservedAnchors = 0;
        var preservedLocations = 0;
        var preservedFreeCells = 0;

        // 1. 评估本层全部输送线与充电桩
        foreach (var anchor in protectedSingleAnchors)
        {
            var before = baselineByAnchor[anchor];
            var blocked = BuildYieldBlockedSet(
                anchor,
                candidate,
                blockerCoord,
                physicalCellsByOthersOfBlocker,
                occupiedChargingStationsByOthers,
                occupiedConveyors);
            var after = EvaluateAnchorReachability(
                topology,
                anchor,
                blocked,
                context,
                otherShuttlesOnSameLayer,
                excludeShuttleCoord: blockerCoord);

            var protection = EvaluateFacilityProtection(before, after, isPrimaryDepartingAnchor: false);
            if (!protection.Passed)
                return null;

            if (!protection.PreservesAllPrimary)
                allPrimaryPreserved = false;
            if (!protection.PreservesAllPrimary || !protection.PreservesAllLocations)
                allIdeal = false;

            preservedAnchors += protection.PreservedAnchors;
            preservedLocations += protection.PreservedLocations;
            preservedFreeCells += protection.PreservedFreeCells;
        }

        // 提升机外侧等候格不能全部当作单点遮挡，改为按每台提升机独立多起点 BFS 评估连通性，
        // 避免单点被堵时只要提升机尚有另一侧出口就不误杀，同时防住所有出口被一并堵死
        if (context.HoistWaitingGroups.Count > 0)
        {
            for (var i = 0; i < context.HoistWaitingGroups.Count; i++)
            {
                var before = baselineByHoistIndex[i];
                var hoistAfterBlocked = BuildYieldHoistBlockedSet(
                    context.HoistWaitingGroups[i],
                    candidate,
                    blockerCoord,
                    physicalCellsByOthersOfBlocker,
                    occupiedChargingStationsByOthers,
                    occupiedConveyors);
                var after = EvaluateMultiSourceReachability(
                    topology,
                    context.HoistWaitingGroups[i],
                    hoistAfterBlocked,
                    context,
                    otherShuttlesOnSameLayer,
                    selfHoistGroupIndex: i,
                    excludeShuttleCoord: blockerCoord);

                var protection = EvaluateFacilityProtection(before, after, isPrimaryDepartingAnchor: false);
                if (!protection.Passed)
                    return null;

                if (!protection.PreservesAllPrimary)
                    allPrimaryPreserved = false;
                if (!protection.PreservesAllPrimary || !protection.PreservesAllLocations)
                    allIdeal = false;

                preservedAnchors += protection.PreservedAnchors;
                preservedLocations += protection.PreservedLocations;
                preservedFreeCells += protection.PreservedFreeCells;
            }
        }

        var tier = allIdeal ? 0 : (allPrimaryPreserved ? 1 : 2);
        return new CandidateEvaluation(tier, preservedAnchors, preservedLocations, preservedFreeCells);
    }

    private static FacilityProtectionResult EvaluateFacilityProtection(
        AnchorReachability before,
        AnchorReachability after,
        bool isPrimaryDepartingAnchor)
    {
        var hadAnyExternalAnchor = before.ReachableHoistCount > 0
            || before.ReachableOtherShuttleCount > 0
            || before.ReachableConveyorCount > 0
            || before.ReachableStationCount > 0
            || before.ReachableLocationCount > 0;

        var hasAnyExternalAnchorAfter = after.ReachableHoistCount > 0
            || after.ReachableOtherShuttleCount > 0
            || after.ReachableConveyorCount > 0
            || after.ReachableStationCount > 0
            || after.ReachableLocationCount > 0;

        // 硬底线 1：原本有任意外部锚点（提升机/他车/输送线/充电桩/库位），停靠后不得归零
        if (hadAnyExternalAnchor && !hasAnyExternalAnchorAfter)
            return default;

        // 硬底线 2：单格锚点原本自由可达格 >= 3 时停靠后不得 <= 1；多等候格提升机按起始格数等比泛化
        if (before.EffectiveStartCount > 0
            && before.ReachableFreeCellCount >= before.EffectiveStartCount + 2
            && after.ReachableFreeCellCount <= before.EffectiveStartCount)
            return default;

        // 硬底线 3：对当前离场主设施，原本有提升机、他车或库位可达时，不得全部截断
        if (isPrimaryDepartingAnchor)
        {
            if (before.ReachableHoistCount > 0 && after.ReachableHoistCount == 0)
                return default;
            if (before.ReachableOtherShuttleCount > 0 && after.ReachableOtherShuttleCount == 0)
                return default;
            if (before.ReachableLocationCount > 0 && after.ReachableLocationCount == 0)
                return default;
        }

        var preservesAllPrimary = after.ReachableHoistCount >= before.ReachableHoistCount
            && after.ReachableOtherShuttleCount >= before.ReachableOtherShuttleCount
            && after.ReachableConveyorCount >= before.ReachableConveyorCount
            && after.ReachableStationCount >= before.ReachableStationCount
            && (before.ReachableLocationCount == 0 || after.ReachableLocationCount > 0);

        var preservesAllLocations = after.ReachableLocationCount >= before.ReachableLocationCount;

        var preservedAnchors = after.ReachableHoistCount
            + after.ReachableOtherShuttleCount
            + after.ReachableConveyorCount
            + after.ReachableStationCount;

        return new FacilityProtectionResult(
            Passed: true,
            PreservesAllPrimary: preservesAllPrimary,
            PreservesAllLocations: preservesAllLocations,
            PreservedAnchors: preservedAnchors,
            PreservedLocations: after.ReachableLocationCount,
            PreservedFreeCells: after.ReachableFreeCellCount);
    }

    private static HashSet<GridCoord> BuildConveyorStandbyBlockedSet(
        GridCoord anchor,
        GridCoord departingConveyor,
        GridCoord? candidate,
        IReadOnlySet<GridCoord> physicalCellsByOthers,
        IReadOnlySet<GridCoord> claimedStandbyThisTick,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlySet<GridCoord> occupiedConveyorsByOthers)
    {
        var blocked = new HashSet<GridCoord>(physicalCellsByOthers);
        blocked.UnionWith(claimedStandbyThisTick);
        blocked.UnionWith(occupiedChargingStationsByOthers);
        blocked.UnionWith(occupiedConveyorsByOthers);
        if (candidate.HasValue)
            blocked.Add(candidate.Value);
        // 锚点自身作为 BFS 起点且离场输送线即将腾空，均不视为阻挡
        blocked.Remove(anchor);
        blocked.Remove(departingConveyor);
        return blocked;
    }

    private static HashSet<GridCoord> BuildYieldBlockedSet(
        GridCoord anchor,
        GridCoord? candidate,
        GridCoord blockerCoord,
        IReadOnlySet<GridCoord> physicalCellsByOthersOfBlocker,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlySet<GridCoord> occupiedConveyors)
    {
        var blocked = new HashSet<GridCoord>(physicalCellsByOthersOfBlocker);
        blocked.UnionWith(occupiedChargingStationsByOthers);
        blocked.UnionWith(occupiedConveyors);
        // 让道车即将离开 blockerCoord，因此基线与停靠态均先腾空 blockerCoord
        blocked.Remove(blockerCoord);
        if (candidate.HasValue)
            blocked.Add(candidate.Value);
        blocked.Remove(anchor);
        return blocked;
    }

    private static HashSet<GridCoord> BuildYieldHoistBlockedSet(
        IReadOnlyList<GridCoord> hoistWaitingCells,
        GridCoord? candidate,
        GridCoord blockerCoord,
        IReadOnlySet<GridCoord> physicalCellsByOthersOfBlocker,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlySet<GridCoord> occupiedConveyors)
    {
        var blocked = new HashSet<GridCoord>(physicalCellsByOthersOfBlocker);
        blocked.UnionWith(occupiedChargingStationsByOthers);
        blocked.UnionWith(occupiedConveyors);
        blocked.Remove(blockerCoord);
        if (candidate.HasValue)
            blocked.Add(candidate.Value);
        // 提升机外侧等候格作为多起点 BFS 种子不视为阻挡（即使当前有他车停靠在等候格上，
        // 仍需保护提升机进出通道不被让道车在瓶颈处封死，避免连同等候格上的他车一并困死）
        foreach (var waiting in hoistWaitingCells)
        {
            if (!candidate.HasValue || waiting != candidate.Value)
                blocked.Remove(waiting);
        }
        return blocked;
    }

    private static AnchorReachability EvaluateAnchorReachability(
        WcsGridTopology topology,
        GridCoord anchorCoord,
        IReadOnlySet<GridCoord> blocked,
        LayerProtectionContext context,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer,
        GridCoord? excludeShuttleCoord = null)
    {
        return EvaluateMultiSourceReachability(
            topology,
            [anchorCoord],
            blocked,
            context,
            otherShuttlesOnSameLayer,
            selfHoistGroupIndex: -1,
            excludeShuttleCoord: excludeShuttleCoord);
    }

    private static AnchorReachability EvaluateMultiSourceReachability(
        WcsGridTopology topology,
        IReadOnlyList<GridCoord> startCoords,
        IReadOnlySet<GridCoord> blocked,
        LayerProtectionContext context,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer,
        int selfHoistGroupIndex,
        GridCoord? excludeShuttleCoord = null)
    {
        var excludedSelfCells = new HashSet<GridCoord>(startCoords);
        var freeReachable = new HashSet<GridCoord>();
        var adjacentToReachable = new HashSet<GridCoord>();
        var queue = new Queue<GridCoord>();

        foreach (var start in startCoords)
        {
            if (blocked.Contains(start) || topology.IsHoistAccess(start))
                continue;
            if (freeReachable.Add(start))
                queue.Enqueue(start);
        }

        var effectiveStartCount = freeReachable.Count;

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in topology.GetNeighbors(current))
            {
                if (topology.IsHoistAccess(next))
                    continue;

                if (blocked.Contains(next))
                {
                    adjacentToReachable.Add(next);
                    continue;
                }

                if (freeReachable.Add(next))
                    queue.Enqueue(next);
            }
        }

        var reachableHoists = 0;
        for (var i = 0; i < context.HoistWaitingGroups.Count; i++)
        {
            if (i == selfHoistGroupIndex)
                continue;
            if (context.HoistWaitingGroups[i].Any(w =>
                (selfHoistGroupIndex < 0 || !excludedSelfCells.Contains(w))
                && freeReachable.Contains(w)))
                reachableHoists++;
        }

        var reachableOtherShuttles = 0;
        foreach (var otherShuttlePos in otherShuttlesOnSameLayer)
        {
            if (excludedSelfCells.Contains(otherShuttlePos))
                continue;
            if (excludeShuttleCoord.HasValue && otherShuttlePos == excludeShuttleCoord.Value)
                continue;
            if (freeReachable.Contains(otherShuttlePos) || adjacentToReachable.Contains(otherShuttlePos))
                reachableOtherShuttles++;
        }

        var reachableConveyors = 0;
        foreach (var conv in context.ConveyorCoords)
        {
            if (excludedSelfCells.Contains(conv))
                continue;
            if (freeReachable.Contains(conv) || adjacentToReachable.Contains(conv))
                reachableConveyors++;
        }

        var reachableStations = 0;
        foreach (var station in context.ChargingStationCoords)
        {
            if (excludedSelfCells.Contains(station))
                continue;
            if (freeReachable.Contains(station) || adjacentToReachable.Contains(station))
                reachableStations++;
        }

        var reachableLocations = 0;
        foreach (var loc in context.LocationCoords)
        {
            if (excludedSelfCells.Contains(loc))
                continue;
            if (freeReachable.Contains(loc))
                reachableLocations++;
        }

        return new AnchorReachability(
            reachableHoists,
            reachableOtherShuttles,
            reachableConveyors,
            reachableStations,
            reachableLocations,
            freeReachable.Count,
            effectiveStartCount);
    }
}
