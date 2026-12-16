using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>单个清障步骤规划（将阻挡容器移入同层缓冲位）。</summary>
public sealed record ClearanceStepPlan(
    long ContainerId,
    long SourceLocationId,
    long TargetBufferId,
    int Layer);

/// <summary>可达性与清障规划结果。</summary>
public sealed record ReachabilityPlanResult(
    bool IsDirectlyReachable,
    IReadOnlyList<ClearanceStepPlan> ClearanceSteps);

/// <summary>WMS 载货可达性校验与 0-1 BFS 清障规划服务。</summary>
public interface IReachabilityService
{
    /// <summary>判断入库目标库位在无需任何清障的前提下是否可从输送线直接到达。</summary>
    Task<bool> IsLocationDirectlyReachableForInboundAsync(
        Location target,
        GridCoord? conveyorCoord = null,
        CancellationToken ct = default);

    /// <summary>为单个入库或出库目标库位规划可达路径与所需的前置清障步骤。</summary>
    Task<ReachabilityPlanResult> PlanForInboundOrOutboundAsync(
        Location target,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        GridCoord? conveyorCoord = null,
        CancellationToken ct = default);

    /// <summary>批量为同一单据的多个出入库目标库位规划可达性与清障（批内共享缓冲位占用与已锁定阻挡状态）。</summary>
    Task<IReadOnlyList<ReachabilityPlanResult>> PlanBatchForInboundOrOutboundAsync(
        IReadOnlyList<Location> targets,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        IReadOnlyList<GridCoord?>? conveyorCoords = null,
        CancellationToken cancellationToken = default);

    /// <summary>为同层或跨层移库规划两段式可达路径（入口→源库位，源库位/目标层井道口→目标库位）及所需清障步骤。</summary>
    Task<ReachabilityPlanResult> PlanForMoveAsync(
        Location source,
        Location target,
        CancellationToken ct = default);

    /// <summary>判断暂存在指定缓冲位的容器当前是否可无障碍返回原库位。</summary>
    Task<bool> CanRestoreFromBufferAsync(
        long bufferPositionId,
        Location originalLocation,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        CancellationToken ct = default);

    /// <summary>判断暂存在指定缓冲位的容器在排除即将腾空容器后，是否可无障碍返回原库位（供 LIFO 批量恢复规划使用）。</summary>
    Task<bool> CanRestoreFromBufferAsync(
        long bufferPositionId,
        Location originalLocation,
        IReadOnlySet<long>? extraBlockedLocationIds,
        IReadOnlySet<long>? vacatingContainerIds,
        CancellationToken ct = default);
}

/// <summary>WMS 载货可达性校验与 0-1 BFS 清障规划服务实现。</summary>
public sealed class ReachabilityService(
    ILayoutRepository layouts,
    ILocationRepository locations,
    IContainerRepository containers) : IReachabilityService
{
    private const int MaxClearanceSteps = 64;
    private const int MaxSearchAttempts = 256;

    public async Task<bool> IsLocationDirectlyReachableForInboundAsync(
        Location target,
        GridCoord? conveyorCoord = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        var state = await LoadPlanningStateAsync(extraBlockedLocationIds: null, ct);
        return IsDirectlyReachableForConveyorAndLocation(state, conveyorCoord, target);
    }

    public async Task<ReachabilityPlanResult> PlanForInboundOrOutboundAsync(
        Location target,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        GridCoord? conveyorCoord = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        IReadOnlyList<GridCoord?>? conveyorCoords = conveyorCoord.HasValue ? [conveyorCoord.Value] : null;
        var results = await PlanBatchForInboundOrOutboundAsync([target], extraBlockedLocationIds, conveyorCoords, ct);
        return results[0];
    }

    public async Task<IReadOnlyList<ReachabilityPlanResult>> PlanBatchForInboundOrOutboundAsync(
        IReadOnlyList<Location> targets,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        IReadOnlyList<GridCoord?>? conveyorCoords = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (conveyorCoords is not null && conveyorCoords.Count != targets.Count)
            throw new ArgumentException("输送线坐标列表长度必须与目标库位列表长度一致", nameof(conveyorCoords));
        if (targets.Count == 0)
            return [];

        foreach (var target in targets)
            ArgumentNullException.ThrowIfNull(target);

        // 单次加载拓扑与库存状态，并在批内跨目标累加缓冲位占用与已清障移除记录，防止缓冲位双分或重复清障
        var state = await LoadPlanningStateAsync(extraBlockedLocationIds, cancellationToken);
        var results = new List<ReachabilityPlanResult>(targets.Count);

        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var conveyorCoord = conveyorCoords is not null ? conveyorCoords[i] : null;
            var steps = new List<ClearanceStepPlan>();

            PlanForConveyorAndLocation(state, conveyorCoord, target, steps);

            // 将已规划库位视作后续明细不可穿越的障碍；若原为空闲库位（入库目标）则标记 ExtraBlocked 以禁止后续任务将其当作可清障在库托盘
            state.BlockedLocationIds.Add(target.Id);
            if (target.Status == LocationStatus.Free)
                state.ExtraBlockedLocationIds.Add(target.Id);
            results.Add(new ReachabilityPlanResult(steps.Count == 0, steps));
        }

        return results;
    }

    public async Task<ReachabilityPlanResult> PlanForMoveAsync(
        Location source,
        Location target,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        if (source.Id == target.Id
            || (source.Layer == target.Layer && source.Row == target.Row && source.Column == target.Column))
        {
            throw new DomainException("移库源库位与目标库位不能相同");
        }

        var state = await LoadPlanningStateAsync(extraBlockedLocationIds: null, ct);
        var steps = new List<ClearanceStepPlan>();
        var sourceHoistStarts = state.Graph.GetHoistAccessCoords(source.Layer);
        var sourceEntryStarts = source.Layer == target.Layer && sourceHoistStarts.Count == 0
            ? state.Graph.GetConveyorCoords(source.Layer)
            : sourceHoistStarts;
        var sourceCoord = ToCoord(source);

        // 第一段：从源层入口（提升机井道口或同层无提升机时的输送线）到达源库位（源库位自身不计为阻挡）
        PlanSegmentOrThrow(
            state,
            sourceEntryStarts,
            sourceEntryStarts,
            sourceCoord,
            source.Layer,
            source.Code,
            unreachablePrefix: "源库位",
            excludedPathLocationIds: null,
            steps);

        var targetCoord = ToCoord(target);
        if (source.Layer != target.Layer)
        {
            // 跨层移库：容器已随穿梭车离开源库位经提升机换层，规划目标层提升机入口到目标库位
            state.BlockedLocationIds.Remove(source.Id);
            var targetHoistStarts = state.Graph.GetHoistAccessCoords(target.Layer);
            PlanSegmentOrThrow(
                state,
                targetHoistStarts,
                targetHoistStarts,
                targetCoord,
                target.Layer,
                target.Code,
                unreachablePrefix: "目标库位",
                excludedPathLocationIds: null,
                steps);
        }
        else
        {
            // 同层移库：源到目标路径排除源库位自身，但前置清障仍需避让尚未移走的源库位
            var excluded = new HashSet<long> { source.Id };
            PlanSegmentOrThrow(
                state,
                [sourceCoord],
                sourceEntryStarts,
                targetCoord,
                target.Layer,
                target.Code,
                unreachablePrefix: "目标库位",
                excludedPathLocationIds: excluded,
                steps);
        }

        return new ReachabilityPlanResult(steps.Count == 0, steps);
    }

    public Task<bool> CanRestoreFromBufferAsync(
        long bufferPositionId,
        Location originalLocation,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        CancellationToken ct = default) =>
        CanRestoreFromBufferAsync(
            bufferPositionId,
            originalLocation,
            extraBlockedLocationIds,
            vacatingContainerIds: null,
            ct);

    public async Task<bool> CanRestoreFromBufferAsync(
        long bufferPositionId,
        Location originalLocation,
        IReadOnlySet<long>? extraBlockedLocationIds,
        IReadOnlySet<long>? vacatingContainerIds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(originalLocation);

        var state = await LoadPlanningStateAsync(extraBlockedLocationIds, ct, vacatingContainerIds);
        if (!state.BuffersById.TryGetValue(bufferPositionId, out var buffer))
            return false;

        var bufferCoord = new GridCoord(buffer.Layer, buffer.Row, buffer.Column);
        var originalCoord = ToCoord(originalLocation);

        // 排除当前容器所在的起始缓冲位，仍避让其他未被标记为“即将腾空”的已占用缓冲位
        var blockedBuffersWithoutSelf = new HashSet<long>(state.BlockedBufferIds);
        blockedBuffersWithoutSelf.Remove(bufferPositionId);

        var blockers = state.Graph.FindMinBlockerChain(
            [bufferCoord],
            originalCoord,
            state.BlockedLocationIds,
            blockedBuffersWithoutSelf);

        return blockers is { Count: 0 };
    }

    private async Task<PlanningState> LoadPlanningStateAsync(
        IReadOnlySet<long>? extraBlockedLocationIds,
        CancellationToken ct,
        IReadOnlySet<long>? vacatingContainerIds = null)
    {
        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        var version = warehouse is null ? null : await layouts.GetCurrentVersionAsync(warehouse.Id, ct);
        if (warehouse is null || version is null)
            throw new DomainException("仓库尚未发布有效布局");

        var cells = await layouts.ListGridCellsAsync(version.Id, ct);
        var buffers = await layouts.ListBufferPositionsAsync(version.Id, ct);
        var allLocations = await locations.ListAllAsync(ct);
        var allContainers = await containers.ListAllAsync(ct);

        var graph = WmsGridGraph.Build(warehouse, cells, allLocations, buffers);
        var locationById = allLocations.ToDictionary(l => l.Id);
        var inStockContainerByLocationId = allContainers
            .Where(c => c.Status == ContainerStatus.InStock && c.LocationId.HasValue)
            .ToDictionary(c => c.LocationId!.Value);

        var blockedLocationIds = allLocations
            .Where(l => l.Status is LocationStatus.Occupied or LocationStatus.Locked or LocationStatus.Reserved)
            .Select(l => l.Id)
            .ToHashSet();

        var extraBlockedSet = extraBlockedLocationIds is not null
            ? new HashSet<long>(extraBlockedLocationIds)
            : [];

        if (extraBlockedLocationIds is not null)
        {
            foreach (var extraId in extraBlockedLocationIds)
                blockedLocationIds.Add(extraId);
        }

        var bufferOccupancy = buffers.ToDictionary(b => b.Id, _ => 0);
        foreach (var container in allContainers)
        {
            if (container.Status == ContainerStatus.Staged
                && (vacatingContainerIds is null || !vacatingContainerIds.Contains(container.Id))
                && container.StagingBufferId.HasValue
                && bufferOccupancy.TryGetValue(container.StagingBufferId.Value, out var count))
            {
                bufferOccupancy[container.StagingBufferId.Value] = count + 1;
            }
        }

        var blockedBufferIds = bufferOccupancy
            .Where(kv => kv.Value > 0)
            .Select(kv => kv.Key)
            .ToHashSet();

        var buffersById = buffers.ToDictionary(b => b.Id);
        var buffersByLayer = buffers
            .GroupBy(b => b.Layer)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<BufferPosition>)g.ToList());

        return new PlanningState(
            graph,
            locationById,
            inStockContainerByLocationId,
            blockedLocationIds,
            extraBlockedSet,
            bufferOccupancy,
            blockedBufferIds,
            buffersById,
            buffersByLayer);
    }

    private static bool IsDirectlyReachableForConveyorAndLocation(
        PlanningState state,
        GridCoord? conveyorCoord,
        Location target)
    {
        var targetCoord = ToCoord(target);
        if (conveyorCoord is GridCoord conv)
        {
            if (conv.Layer == target.Layer)
            {
                var blockers = state.Graph.FindMinBlockerChain(
                    [conv],
                    targetCoord,
                    state.BlockedLocationIds,
                    state.BlockedBufferIds);
                return blockers is { Count: 0 };
            }

            return IsDirectlyReachableCrossLayer(state, [conv], conv.Layer, target);
        }

        var sameLayerConveyors = state.Graph.GetConveyorCoords(target.Layer);
        if (sameLayerConveyors.Count > 0)
        {
            var blockers = state.Graph.FindMinBlockerChain(
                sameLayerConveyors,
                targetCoord,
                state.BlockedLocationIds,
                state.BlockedBufferIds);
            return blockers is { Count: 0 };
        }

        var allConveyors = state.Graph.GetAllConveyorCoords();
        if (allConveyors.Count > 0)
            return IsDirectlyReachableCrossLayer(state, allConveyors, allConveyors[0].Layer, target);

        // 历史测试布局不含输送线格时，回退至同层提升机井道口
        var fallbackStarts = state.Graph.GetHoistAccessCoords(target.Layer);
        var fallbackBlockers = state.Graph.FindMinBlockerChain(
            fallbackStarts,
            targetCoord,
            state.BlockedLocationIds,
            state.BlockedBufferIds);
        return fallbackBlockers is { Count: 0 };
    }

    private static List<(GridCoord ConveyorHoist, GridCoord TargetHoist)> GetPairedHoists(
        WmsGridGraph graph,
        int conveyorLayer,
        int targetLayer)
    {
        var convHoists = graph.GetHoistAccessCoords(conveyorLayer);
        var targetHoists = graph.GetHoistAccessCoords(targetLayer);
        if (convHoists.Count == 0 || targetHoists.Count == 0)
            return [];

        var targetByShaft = targetHoists.ToDictionary(h => (h.Row, h.Column));
        var pairs = new List<(GridCoord ConveyorHoist, GridCoord TargetHoist)>();
        foreach (var convHoist in convHoists.OrderBy(h => h.Row).ThenBy(h => h.Column))
        {
            if (targetByShaft.TryGetValue((convHoist.Row, convHoist.Column), out var targetHoist))
                pairs.Add((convHoist, targetHoist));
        }

        return pairs;
    }

    private static bool IsDirectlyReachableCrossLayer(
        PlanningState state,
        IReadOnlyList<GridCoord> conveyorStarts,
        int conveyorLayer,
        Location target)
    {
        var pairedHoists = GetPairedHoists(state.Graph, conveyorLayer, target.Layer);
        if (pairedHoists.Count == 0)
            return false;

        var targetCoord = ToCoord(target);
        foreach (var (convHoist, targetHoist) in pairedHoists)
        {
            var seg1 = state.Graph.FindMinBlockerChain(
                conveyorStarts,
                convHoist,
                state.BlockedLocationIds,
                state.BlockedBufferIds,
                allowHoistAccessGoal: true);
            if (seg1 is not { Count: 0 })
                continue;

            var seg2 = state.Graph.FindMinBlockerChain(
                [targetHoist],
                targetCoord,
                state.BlockedLocationIds,
                state.BlockedBufferIds);
            if (seg2 is { Count: 0 })
                return true;
        }

        return false;
    }

    private static void PlanForConveyorAndLocation(
        PlanningState state,
        GridCoord? conveyorCoord,
        Location target,
        List<ClearanceStepPlan> steps)
    {
        var targetCoord = ToCoord(target);
        if (conveyorCoord is GridCoord conv)
        {
            if (conv.Layer == target.Layer)
            {
                var anchors = MergeAnchors([conv], state.Graph.GetHoistAccessCoords(target.Layer));
                PlanSegmentOrThrow(
                    state,
                    [conv],
                    anchors,
                    targetCoord,
                    target.Layer,
                    target.Code,
                    unreachablePrefix: "目标库位",
                    excludedPathLocationIds: null,
                    steps);
                return;
            }

            PlanCrossLayerConveyorToTarget(state, [conv], conv.Layer, target, steps);
            return;
        }

        var sameLayerConveyors = state.Graph.GetConveyorCoords(target.Layer);
        if (sameLayerConveyors.Count > 0)
        {
            var anchors = MergeAnchors(sameLayerConveyors, state.Graph.GetHoistAccessCoords(target.Layer));
            PlanSegmentOrThrow(
                state,
                sameLayerConveyors,
                anchors,
                targetCoord,
                target.Layer,
                target.Code,
                unreachablePrefix: "目标库位",
                excludedPathLocationIds: null,
                steps);
            return;
        }

        var allConveyors = state.Graph.GetAllConveyorCoords();
        if (allConveyors.Count > 0)
        {
            PlanCrossLayerConveyorToTarget(state, allConveyors, allConveyors[0].Layer, target, steps);
            return;
        }

        // 历史测试布局不含输送线格时，回退至同层提升机井道口
        var fallbackStarts = state.Graph.GetHoistAccessCoords(target.Layer);
        PlanSegmentOrThrow(
            state,
            fallbackStarts,
            fallbackStarts,
            targetCoord,
            target.Layer,
            target.Code,
            unreachablePrefix: "目标库位",
            excludedPathLocationIds: null,
            steps);
    }

    private static void PlanCrossLayerConveyorToTarget(
        PlanningState state,
        IReadOnlyList<GridCoord> conveyorStarts,
        int conveyorLayer,
        Location target,
        List<ClearanceStepPlan> steps)
    {
        var convHoists = state.Graph.GetHoistAccessCoords(conveyorLayer);
        var targetHoists = state.Graph.GetHoistAccessCoords(target.Layer);
        if (convHoists.Count == 0 || targetHoists.Count == 0)
            throw new DomainException("跨层出入库缺少提升机井道口");

        var pairedHoists = GetPairedHoists(state.Graph, conveyorLayer, target.Layer);
        if (pairedHoists.Count == 0)
            throw new DomainException("跨层出入库缺少可用的贯通提升机井道口");

        var targetCoord = ToCoord(target);
        (GridCoord ConveyorHoist, GridCoord TargetHoist)? bestPair = null;
        var bestTotalBlockers = int.MaxValue;
        // 遍历所有贯通同一井道的配对提升机，择优选择两段清障总数最少的井道口
        foreach (var pair in pairedHoists)
        {
            var seg1 = state.Graph.FindMinBlockerChain(
                conveyorStarts,
                pair.ConveyorHoist,
                state.BlockedLocationIds,
                state.BlockedBufferIds,
                allowHoistAccessGoal: true);
            if (seg1 is null)
                continue;

            var seg2 = state.Graph.FindMinBlockerChain(
                [pair.TargetHoist],
                targetCoord,
                state.BlockedLocationIds,
                state.BlockedBufferIds);
            if (seg2 is null)
                continue;

            var totalBlockers = seg1.Count + seg2.Count;
            if (totalBlockers < bestTotalBlockers)
            {
                bestTotalBlockers = totalBlockers;
                bestPair = pair;
            }
        }

        if (bestPair is null)
            throw new DomainException("跨层出入库缺少可用的贯通提升机井道口");

        var (bestConvHoist, bestTargetHoist) = bestPair.Value;
        var convAnchors = MergeAnchors(conveyorStarts, convHoists);
        var hoistCode = $"L{bestConvHoist.Layer}-R{bestConvHoist.Row}-C{bestConvHoist.Column}";
        PlanSegmentOrThrow(
            state,
            conveyorStarts,
            convAnchors,
            bestConvHoist,
            conveyorLayer,
            hoistCode,
            unreachablePrefix: "提升机井道口",
            excludedPathLocationIds: null,
            steps,
            allowHoistAccessGoal: true);

        PlanSegmentOrThrow(
            state,
            [bestTargetHoist],
            [bestTargetHoist],
            targetCoord,
            target.Layer,
            target.Code,
            unreachablePrefix: "目标库位",
            excludedPathLocationIds: null,
            steps);
    }

    private static IReadOnlyList<GridCoord> MergeAnchors(
        IReadOnlyList<GridCoord> primary,
        IReadOnlyList<GridCoord> secondary)
    {
        if (secondary.Count == 0)
            return primary;
        if (primary.Count == 0)
            return secondary;

        var merged = new List<GridCoord>(primary.Count + secondary.Count);
        var seen = new HashSet<GridCoord>();
        foreach (var coord in primary)
        {
            if (seen.Add(coord))
                merged.Add(coord);
        }

        foreach (var coord in secondary)
        {
            if (seen.Add(coord))
                merged.Add(coord);
        }

        return merged;
    }

    private static void PlanSegmentOrThrow(
        PlanningState state,
        IReadOnlyList<GridCoord> starts,
        IReadOnlyList<GridCoord> emptyReachStarts,
        GridCoord targetCoord,
        int layer,
        string targetCode,
        string unreachablePrefix,
        IReadOnlySet<long>? excludedPathLocationIds,
        List<ClearanceStepPlan> steps,
        bool allowHoistAccessGoal = false)
    {
        var searchAttempts = 0;
        var failure = TryPlanRecursive(
            state,
            starts,
            emptyReachStarts,
            targetCoord,
            layer,
            excludedPathLocationIds,
            steps,
            ref searchAttempts,
            allowHoistAccessGoal);

        switch (failure)
        {
            case PlanFailure.None:
                return;
            case PlanFailure.Unreachable:
                throw new DomainException($"{unreachablePrefix} {targetCode} 拓扑不可达");
            case PlanFailure.MaxStepsExceeded:
                throw new DomainException($"{unreachablePrefix} {targetCode} 清障步骤超过上限 {MaxClearanceSteps}，无法规划");
            case PlanFailure.NoAvailableBuffer:
                throw new DomainException($"第 {layer} 层可用缓冲位不足或通路受阻，无法清障");
        }
    }

    private static PlanFailure TryPlanRecursive(
        PlanningState state,
        IReadOnlyList<GridCoord> starts,
        IReadOnlyList<GridCoord> emptyReachStarts,
        GridCoord targetCoord,
        int layer,
        IReadOnlySet<long>? excludedPathLocationIds,
        List<ClearanceStepPlan> steps,
        ref int searchAttempts,
        bool allowHoistAccessGoal = false)
    {
        var blockedForPath = BuildPathBlockedSet(state.BlockedLocationIds, excludedPathLocationIds);
        var chain = state.Graph.FindMinBlockerChain(
            starts,
            targetCoord,
            blockedForPath,
            state.BlockedBufferIds,
            allowHoistAccessGoal);

        if (chain is null)
            return PlanFailure.Unreachable;

        if (chain.Count == 0)
            return PlanFailure.None;

        if (steps.Count >= MaxClearanceSteps)
            return PlanFailure.MaxStepsExceeded;

        // 取路径最靠近入口的第一个阻挡库位，实现由外向里清障（先清外层，才能腾出通路清里层）
        var blockerLocId = chain[0];
        var (blockerLoc, container) = ResolveClearableBlockerOrThrow(state, blockerLocId);
        var blockerCoord = ToCoord(blockerLoc);

        // 载货段受阻前，必须确认空车本身可以从入口（输送线或同层提升机井道口）驶抵该阻挡库位取货
        if (!state.Graph.CanEmptyShuttleReach(emptyReachStarts, blockerCoord))
            throw new DomainException($"空车无法到达阻挡库位 {blockerLoc.Code}");

        var candidateBuffers = FindCandidateBuffers(state, layer, blockerLocId, blockerCoord);
        if (candidateBuffers.Count == 0)
            return PlanFailure.NoAvailableBuffer;

        var lastFailure = PlanFailure.NoAvailableBuffer;
        foreach (var buffer in candidateBuffers)
        {
            if (searchAttempts >= MaxSearchAttempts)
                break;

            searchAttempts++;

            // 试探将该阻挡容器暂存至当前候选缓冲位，并临时更新阻挡集合与缓冲位占用后递归规划剩余路径
            var wasBufferBlocked = state.BlockedBufferIds.Contains(buffer.Id);
            state.BlockedLocationIds.Remove(blockerLocId);
            state.BufferOccupancy[buffer.Id]++;
            state.BlockedBufferIds.Add(buffer.Id);
            steps.Add(new ClearanceStepPlan(container.Id, blockerLocId, buffer.Id, layer));

            var result = TryPlanRecursive(
                state,
                starts,
                emptyReachStarts,
                targetCoord,
                layer,
                excludedPathLocationIds,
                steps,
                ref searchAttempts,
                allowHoistAccessGoal);

            if (result == PlanFailure.None)
                return PlanFailure.None;

            // 回溯：当前缓冲位选择阻塞了后续清障通路，尝试下一可用缓冲位
            steps.RemoveAt(steps.Count - 1);
            state.BufferOccupancy[buffer.Id]--;
            if (!wasBufferBlocked)
                state.BlockedBufferIds.Remove(buffer.Id);
            state.BlockedLocationIds.Add(blockerLocId);

            lastFailure = result;
        }

        return lastFailure;
    }

    private static IReadOnlySet<long> BuildPathBlockedSet(
        HashSet<long> blockedLocationIds,
        IReadOnlySet<long>? excludedPathLocationIds)
    {
        if (excludedPathLocationIds is null || excludedPathLocationIds.Count == 0)
            return blockedLocationIds;

        var filtered = new HashSet<long>(blockedLocationIds);
        foreach (var id in excludedPathLocationIds)
            filtered.Remove(id);
        return filtered;
    }

    private static (Location Location, Container Container) ResolveClearableBlockerOrThrow(
        PlanningState state,
        long blockerLocId)
    {
        if (!state.LocationById.TryGetValue(blockerLocId, out var blockerLoc))
            throw new DomainException($"阻挡库位 {blockerLocId} 不存在");

        if (blockerLoc.Status == LocationStatus.Locked)
            throw new DomainException($"阻挡库位 {blockerLoc.Code} 当前处于锁定态，无法自动清障");

        if (blockerLoc.Status == LocationStatus.Reserved)
            throw new DomainException($"阻挡库位 {blockerLoc.Code} 当前处于预留态，无法自动清障");

        if (state.ExtraBlockedLocationIds.Contains(blockerLocId))
            throw new DomainException($"库位 {blockerLoc.Code} 已被同批次前置明细占用，无法穿过该库位到达目标库位");

        if (!state.InStockContainerByLocationId.TryGetValue(blockerLocId, out var container))
            throw new DomainException($"阻挡库位 {blockerLoc.Code} 未找到在库容器，无法自动清障");

        return (blockerLoc, container);
    }

    private static List<BufferPosition> FindCandidateBuffers(
        PlanningState state,
        int layer,
        long blockerLocId,
        GridCoord blockerCoord)
    {
        if (!state.BuffersByLayer.TryGetValue(layer, out var layerBuffers))
            return [];

        var blockedWithoutBlocker = new HashSet<long>(state.BlockedLocationIds);
        blockedWithoutBlocker.Remove(blockerLocId);

        var candidates = new List<BufferPosition>();
        foreach (var buffer in layerBuffers)
        {
            if (state.BufferOccupancy[buffer.Id] >= buffer.Capacity)
                continue;

            var bufCoord = new GridCoord(buffer.Layer, buffer.Row, buffer.Column);
            var bufChain = state.Graph.FindMinBlockerChain(
                [blockerCoord],
                bufCoord,
                blockedWithoutBlocker,
                state.BlockedBufferIds);

            if (bufChain is { Count: 0 })
                candidates.Add(buffer);
        }

        return candidates;
    }

    private static GridCoord ToCoord(Location location) =>
        new(location.Layer, location.Row, location.Column);

    private enum PlanFailure
    {
        None,
        Unreachable,
        MaxStepsExceeded,
        NoAvailableBuffer,
    }

    private sealed record PlanningState(
        WmsGridGraph Graph,
        Dictionary<long, Location> LocationById,
        Dictionary<long, Container> InStockContainerByLocationId,
        HashSet<long> BlockedLocationIds,
        HashSet<long> ExtraBlockedLocationIds,
        Dictionary<long, int> BufferOccupancy,
        HashSet<long> BlockedBufferIds,
        Dictionary<long, BufferPosition> BuffersById,
        Dictionary<int, IReadOnlyList<BufferPosition>> BuffersByLayer);
}
