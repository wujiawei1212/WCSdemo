using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Wms.Services;

/// <summary>默认入库库位分配策略：同 SKU 邻近优先 + 排/列/层顺序 + 直达优先、清障兜底。</summary>
public sealed class DefaultLocationAllocationStrategy(
    ILocationRepository locations,
    IContainerRepository containers,
    IReachabilityService reachabilityService) : ILocationAllocationStrategy
{
    public async Task<Location?> AllocateAsync(
        long itemId,
        IReadOnlySet<long>? excludedLocationIds = null,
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
            .OrderBy(c => ComputeMinDistance(c, referenceLocations))
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column)
            .ThenBy(c => c.Layer)
            .ToList();

        // 第一轮：优先返回首个直接载货可达的空库位
        foreach (var candidate in orderedCandidates)
        {
            if (await reachabilityService.IsLocationDirectlyReachableForInboundAsync(candidate, cancellationToken))
                return candidate;
        }

        // 第二轮：若无直达空位，回退到首个可完成清障规划的空库位
        foreach (var candidate in orderedCandidates)
        {
            try
            {
                await reachabilityService.PlanForInboundOrOutboundAsync(
                    candidate,
                    extraBlockedLocationIds: null,
                    cancellationToken);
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

    private static int ComputeMinDistance(Location candidate, IReadOnlyList<Location> references)
    {
        if (references.Count == 0)
            return 0;

        var minDistance = int.MaxValue;
        foreach (var reference in references)
        {
            var distance = Math.Abs(candidate.Layer - reference.Layer) * 100
                + Math.Abs(candidate.Row - reference.Row)
                + Math.Abs(candidate.Column - reference.Column);
            if (distance < minDistance)
                minDistance = distance;
        }

        return minDistance;
    }
}
