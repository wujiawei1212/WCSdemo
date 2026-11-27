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
    Task<bool> IsLocationDirectlyReachableForInboundAsync(
        Location target,
        CancellationToken ct = default);

    Task<ReachabilityPlanResult> PlanForInboundOrOutboundAsync(
        Location target,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<ReachabilityPlanResult>> PlanBatchForInboundOrOutboundAsync(
        IReadOnlyList<Location> targets,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        CancellationToken cancellationToken = default);

    Task<ReachabilityPlanResult> PlanForMoveAsync(
        Location source,
        Location target,
        CancellationToken ct = default);

    Task<bool> CanRestoreFromBufferAsync(
        long bufferPositionId,
        Location originalLocation,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        CancellationToken ct = default);

    Task<bool> CanRestoreFromBufferAsync(
        long bufferPositionId,
        Location originalLocation,
        IReadOnlySet<long>? extraBlockedLocationIds,
        IReadOnlySet<long>? vacatingContainerIds,
        CancellationToken ct = default);
}

public sealed class ReachabilityService(
    ILayoutRepository layouts,
    ILocationRepository locations,
    IContainerRepository containers) : IReachabilityService
{
    private const int MaxClearanceSteps = 64;
    private const int MaxSearchAttempts = 256;

    public async Task<bool> IsLocationDirectlyReachableForInboundAsync(
        Location target,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        var state = await LoadPlanningStateAsync(extraBlockedLocationIds: null, ct);
        var starts = state.Graph.GetHoistAccessCoords(target.Layer);
        var targetCoord = ToCoord(target);
        var blockers = state.Graph.FindMinBlockerChain(
            starts,
            targetCoord,
            state.BlockedLocationIds,
            state.BlockedBufferIds);

        return blockers is { Count: 0 };
    }

    public async Task<ReachabilityPlanResult> PlanForInboundOrOutboundAsync(
        Location target,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var results = await PlanBatchForInboundOrOutboundAsync([target], extraBlockedLocationIds, ct);
        return results[0];
    }

    public async Task<IReadOnlyList<ReachabilityPlanResult>> PlanBatchForInboundOrOutboundAsync(
        IReadOnlyList<Location> targets,
        IReadOnlySet<long>? extraBlockedLocationIds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0)
            return [];

        foreach (var target in targets)
            ArgumentNullException.ThrowIfNull(target);

        // 单次加载拓扑与库存状态，并在批内跨目标累加缓冲位占用与已清障移除记录，防止缓冲位双分或重复清障
        var state = await LoadPlanningStateAsync(extraBlockedLocationIds, cancellationToken);
        var results = new List<ReachabilityPlanResult>(targets.Count);

        foreach (var target in targets)
        {
            var starts = state.Graph.GetHoistAccessCoords(target.Layer);
            var steps = new List<ClearanceStepPlan>();

            PlanSegmentOrThrow(
                state,
                starts,
                starts,
                ToCoord(target),
                target.Layer,
                target.Code,
                unreachablePrefix: "目标库位",
                excludedPathLocationIds: null,
                steps);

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
        var sourceCoord = ToCoord(source);

        // 第一段：从源层提升机入口到达源库位（源库位自身不计为阻挡）
        PlanSegmentOrThrow(
            state,
            sourceHoistStarts,
            sourceHoistStarts,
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
                sourceHoistStarts,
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

        // 排除当前容器所在的起始缓冲位，仍避让其他被占用缓冲位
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

    private static void PlanSegmentOrThrow(
        PlanningState state,
        IReadOnlyList<GridCoord> starts,
        IReadOnlyList<GridCoord> emptyReachStarts,
        GridCoord targetCoord,
        int layer,
        string targetCode,
        string unreachablePrefix,
        IReadOnlySet<long>? excludedPathLocationIds,
        List<ClearanceStepPlan> steps)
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
            ref searchAttempts);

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
        ref int searchAttempts)
    {
        var blockedForPath = BuildPathBlockedSet(state.BlockedLocationIds, excludedPathLocationIds);
        var chain = state.Graph.FindMinBlockerChain(
            starts,
            targetCoord,
            blockedForPath,
            state.BlockedBufferIds);

        if (chain is null)
            return PlanFailure.Unreachable;

        if (chain.Count == 0)
            return PlanFailure.None;

        if (steps.Count >= MaxClearanceSteps)
            return PlanFailure.MaxStepsExceeded;

        // 取路径最靠近入口的第一个阻挡库位，实现由近及远清障
        var blockerLocId = chain[0];
        var (blockerLoc, container) = ResolveClearableBlockerOrThrow(state, blockerLocId);
        var blockerCoord = ToCoord(blockerLoc);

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
                ref searchAttempts);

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
