using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Wms.Services;

/// <summary>库存容器只读视图。</summary>
public sealed record ContainerView(
    long Id,
    string Barcode,
    long ItemId,
    string Sku,
    string ItemName,
    int Quantity,
    ContainerStatus Status,
    long? LocationId,
    string? LocationCode,
    int? Row,
    int? Column,
    int? Layer,
    long? StagingBufferId,
    long? OriginalLocationId,
    long? StagedByTaskId,
    string BatchNo,
    DateTime InboundAt);

/// <summary>库存流水只读视图。</summary>
public sealed record InventoryTransactionView(
    long Id,
    InventoryTransactionType Type,
    long ItemId,
    string Sku,
    string ItemName,
    int Quantity,
    long? ContainerId,
    string? ContainerBarcode,
    long? FromLocationId,
    string? FromLocationCode,
    long? ToLocationId,
    string? ToLocationCode,
    long? FromBufferId,
    long? ToBufferId,
    string? OrderNo,
    DateTime OccurredAt);

/// <summary>库存容器与流水查询服务。</summary>
public interface IInventoryService
{
    Task<IReadOnlyList<ContainerView>> ListContainersAsync(
        string? sku = null,
        long? itemId = null,
        ContainerStatus? status = null,
        string? batchNo = null,
        CancellationToken ct = default);

    Task<ContainerView?> GetContainerByIdAsync(long id, CancellationToken ct = default);

    Task<IReadOnlyList<InventoryTransactionView>> ListTransactionsAsync(
        long? containerId = null,
        int take = 100,
        CancellationToken ct = default);
}

public sealed class InventoryService(
    IContainerRepository containers,
    IItemRepository items,
    ILocationRepository locations,
    IInventoryTransactionRepository transactions) : IInventoryService
{
    public async Task<IReadOnlyList<ContainerView>> ListContainersAsync(
        string? sku = null,
        long? itemId = null,
        ContainerStatus? status = null,
        string? batchNo = null,
        CancellationToken ct = default)
    {
        var normalizedBatchNo = string.IsNullOrWhiteSpace(batchNo)
            ? null
            : Container.NormalizeBatchNo(batchNo);

        var effectiveItemId = itemId;
        if (!string.IsNullOrWhiteSpace(sku))
        {
            var itemBySku = await items.GetBySkuAsync(sku.Trim(), ct);
            if (itemBySku is null || (itemId.HasValue && itemBySku.Id != itemId.Value))
                return [];

            effectiveItemId = itemBySku.Id;
        }

        var rawContainers = effectiveItemId.HasValue
            ? await containers.ListByItemAsync(effectiveItemId.Value, ct)
            : await containers.ListAllAsync(ct);

        IEnumerable<Container> query = rawContainers;
        if (status.HasValue)
            query = query.Where(c => c.Status == status.Value);
        if (normalizedBatchNo is not null)
            query = query.Where(c => string.Equals(c.BatchNo, normalizedBatchNo, StringComparison.Ordinal));

        var filtered = query.ToList();

        if (filtered.Count == 0)
            return [];

        var itemById = (await items.ListAsync(ct)).ToDictionary(i => i.Id);
        var locationById = await LoadLocationLookupAsync(filtered.Select(c => c.LocationId), ct);

        return filtered.Select(c =>
        {
            itemById.TryGetValue(c.ItemId, out var item);
            Location? location = null;
            if (c.LocationId.HasValue)
                locationById.TryGetValue(c.LocationId.Value, out location);

            return MapContainer(c, item, location);
        }).ToList();
    }

    public async Task<ContainerView?> GetContainerByIdAsync(long id, CancellationToken ct = default)
    {
        var container = await containers.GetByIdAsync(id, ct);
        if (container is null)
            return null;

        var item = await items.GetByIdAsync(container.ItemId, ct);
        var location = container.LocationId.HasValue
            ? await locations.GetByIdAsync(container.LocationId.Value, ct)
            : null;

        return MapContainer(container, item, location);
    }

    public async Task<IReadOnlyList<InventoryTransactionView>> ListTransactionsAsync(
        long? containerId = null,
        int take = 100,
        CancellationToken ct = default)
    {
        if (take is <= 0 or > 500)
            throw new DomainException("单次查询条数必须在 1–500 之间");

        var txList = containerId.HasValue
            ? (await transactions.ListByContainerAsync(containerId.Value, ct)).Take(take).ToList()
            : await transactions.ListRecentAsync(take, ct);

        if (txList.Count == 0)
            return [];

        var itemById = (await items.ListAsync(ct)).ToDictionary(i => i.Id);
        var locationById = await LoadLocationLookupAsync(
            txList.SelectMany(t => new[] { t.FromLocationId, t.ToLocationId }),
            ct);
        var containerById = await LoadContainerLookupAsync(containerId, txList, ct);

        return txList.Select(tx =>
        {
            itemById.TryGetValue(tx.ItemId, out var item);

            string? containerBarcode = null;
            if (tx.ContainerId.HasValue && containerById.TryGetValue(tx.ContainerId.Value, out var c))
                containerBarcode = c.Barcode;

            string? fromLocCode = null;
            if (tx.FromLocationId.HasValue && locationById.TryGetValue(tx.FromLocationId.Value, out var fromLoc))
                fromLocCode = fromLoc.Code;

            string? toLocCode = null;
            if (tx.ToLocationId.HasValue && locationById.TryGetValue(tx.ToLocationId.Value, out var toLoc))
                toLocCode = toLoc.Code;

            return new InventoryTransactionView(
                tx.Id,
                tx.Type,
                tx.ItemId,
                item?.Sku ?? string.Empty,
                item?.Name ?? string.Empty,
                tx.Quantity,
                tx.ContainerId,
                containerBarcode,
                tx.FromLocationId,
                fromLocCode,
                tx.ToLocationId,
                toLocCode,
                tx.FromBufferId,
                tx.ToBufferId,
                tx.OrderNo,
                tx.OccurredAt);
        }).ToList();
    }

    private async Task<Dictionary<long, Location>> LoadLocationLookupAsync(
        IEnumerable<long?> nullableLocationIds,
        CancellationToken ct)
    {
        var locationIds = nullableLocationIds
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        return locationIds.Count > 0
            ? (await locations.ListByIdsAsync(locationIds, ct)).ToDictionary(l => l.Id)
            : [];
    }

    private async Task<Dictionary<long, Container>> LoadContainerLookupAsync(
        long? containerId,
        IReadOnlyList<InventoryTransaction> txList,
        CancellationToken ct)
    {
        if (containerId.HasValue)
        {
            var single = await containers.GetByIdAsync(containerId.Value, ct);
            return single is null ? [] : new Dictionary<long, Container> { [single.Id] = single };
        }

        if (txList.All(t => !t.ContainerId.HasValue))
            return [];

        return (await containers.ListAllAsync(ct)).ToDictionary(c => c.Id);
    }

    private static ContainerView MapContainer(Container container, Item? item, Location? location) =>
        new(
            container.Id,
            container.Barcode,
            container.ItemId,
            item?.Sku ?? string.Empty,
            item?.Name ?? string.Empty,
            container.Quantity,
            container.Status,
            container.LocationId,
            location?.Code,
            location?.Row,
            location?.Column,
            location?.Layer,
            container.StagingBufferId,
            container.OriginalLocationId,
            container.StagedByTaskId,
            container.BatchNo,
            container.InboundAt);
}
