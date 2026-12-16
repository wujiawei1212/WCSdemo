using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>默认入库库位分配策略：同 SKU 邻近优先 + 输送线同层就近 + 排/列/层顺序 + 直达优先、清障兜底。</summary>
public sealed class DefaultLocationAllocationStrategy(
    ILocationRepository locations,
    IContainerRepository containers,
    IReachabilityService reachabilityService) : ILocationAllocationStrategy
{
    /// <summary>按候选评分排序后，先尝试零清障直达空库位，无直达时再回退到可清障空库位。</summary>
    public async Task<Location?> AllocateAsync(
        long itemId,
        IReadOnlySet<long>? excludedLocationIds = null,
        GridCoord? sourceConveyorCoord = null,
        CancellationToken cancellationToken = default)
    {
        var freeLocations = await locations.ListByStatusAsync(LocationStatus.Free, cancellationToken);
        var candidates = excludedLocationIds is { Count: > 0 }
            ? freeLocations.Where(l => !excludedLocationIds.Contains(l.Id)).ToList()
            : freeLocations.ToList();

        if (candidates.Count == 0)
            return null;

        var referenceLocations = await LoadSameSkuReferenceLocationsAsync(itemId, cancellationToken);

        var orderedCandidates = candidates
            .OrderBy(c => ComputePriorityDistance(c, referenceLocations, sourceConveyorCoord))
            .ThenBy(c => ComputeConveyorDistance(c, sourceConveyorCoord))
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column)
            .ThenBy(c => c.Layer)
            .ToList();

        // 第一轮：优先返回首个直接载货可达的空库位
        foreach (var candidate in orderedCandidates)
        {
            if (await reachabilityService.IsLocationDirectlyReachableForInboundAsync(
                    candidate,
                    sourceConveyorCoord,
                    cancellationToken))
            {
                return candidate;
            }
        }

        // 第二轮：若无直达空位，回退到首个可完成清障规划的空库位
        foreach (var candidate in orderedCandidates)
        {
            try
            {
                await reachabilityService.PlanForInboundOrOutboundAsync(
                    candidate,
                    extraBlockedLocationIds: null,
                    conveyorCoord: sourceConveyorCoord,
                    ct: cancellationToken);
                return candidate;
            }
            catch (DomainException)
            {
                // 当前候选库位不可达或无法清障，继续校验下一候选库位
            }
        }

        return null;
    }

    private async Task<IReadOnlyList<Location>> LoadSameSkuReferenceLocationsAsync(
        long itemId,
        CancellationToken cancellationToken)
    {
        var itemContainers = await containers.ListByItemAsync(itemId, cancellationToken);
        var refLocationIds = itemContainers
            .Where(c => c.Status == ContainerStatus.InStock && c.LocationId.HasValue)
            .Select(c => c.LocationId!.Value)
            .Distinct()
            .ToList();

        if (refLocationIds.Count == 0)
            return [];

        return await locations.ListByIdsAsync(refLocationIds, cancellationToken);
    }

    private static int ComputePriorityDistance(
        Location candidate,
        IReadOnlyList<Location> references,
        GridCoord? sourceConveyorCoord)
    {
        // 有同 SKU 在库时优先贴近同款存放以形成聚集；无在库记录时退回按入库输送线距离排序
        if (references.Count > 0)
            return ComputeMinDistance(candidate, references);

        return ComputeConveyorDistance(candidate, sourceConveyorCoord);
    }

    private static int ComputeConveyorDistance(Location candidate, GridCoord? sourceConveyorCoord)
    {
        if (sourceConveyorCoord is not GridCoord conveyor)
            return 0;

        // 层差权重放大至 100，确保同层空位优先于跨层（减少提升机换层开销）
        return Math.Abs(candidate.Layer - conveyor.Layer) * 100
            + Math.Abs(candidate.Row - conveyor.Row)
            + Math.Abs(candidate.Column - conveyor.Column);
    }

    private static int ComputeMinDistance(Location candidate, IReadOnlyList<Location> references)
    {
        if (references.Count == 0)
            return 0;

        var minDistance = int.MaxValue;
        foreach (var reference in references)
        {
            // 层差权重放大至 100，优先在同层邻近排/列聚集同 SKU
            var distance = Math.Abs(candidate.Layer - reference.Layer) * 100
                + Math.Abs(candidate.Row - reference.Row)
                + Math.Abs(candidate.Column - reference.Column);
            if (distance < minDistance)
                minDistance = distance;
        }

        return minDistance;
    }
}
