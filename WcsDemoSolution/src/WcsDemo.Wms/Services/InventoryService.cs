using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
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
    DateTime InboundAt,
    string? StagingBufferCode = null,
    string? OriginalLocationCode = null,
    string? StagedByTaskNo = null);

/// <summary>库存流水只读视图（支持已重建历史库位编码的回溯展示）。</summary>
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
    DateTime OccurredAt,
    string? FromBufferCode = null,
    string? ToBufferCode = null);

/// <summary>库存容器与流水查询服务。</summary>
public interface IInventoryService
{
    /// <summary>按物料、状态与批次号筛选查询在库/暂存/出库容器视图。</summary>
    Task<IReadOnlyList<ContainerView>> ListContainersAsync(
        string? sku = null,
        long? itemId = null,
        ContainerStatus? status = null,
        string? batchNo = null,
        CancellationToken ct = default);

    /// <summary>按主键查询单个容器详情视图。</summary>
    Task<ContainerView?> GetContainerByIdAsync(long id, CancellationToken ct = default);

    /// <summary>查询最近库存流水或指定容器的完整流水记录。</summary>
    /// <param name="containerId">可选容器主键；为空时按时间倒序取全局最近流水。</param>
    /// <param name="take">单次最大返回条数（1–500）。</param>
    /// <param name="ct">取消令牌。</param>
    Task<IReadOnlyList<InventoryTransactionView>> ListTransactionsAsync(
        long? containerId = null,
        int take = 100,
        CancellationToken ct = default);
}

/// <summary>库存容器与流水查询服务实现。</summary>
public sealed class InventoryService(
    IContainerRepository containers,
    IItemRepository items,
    ILocationRepository locations,
    IInventoryTransactionRepository transactions,
    ILayoutRepository layouts,
    ITransferTaskRepository tasks) : IInventoryService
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
        var locationById = await LoadEntityLookupAsync(
            filtered.SelectMany(c => new[] { c.LocationId, c.OriginalLocationId }),
            locations.ListByIdsAsync,
            ct);
        var bufferById = await LoadEntityLookupAsync(
            filtered.Select(c => c.StagingBufferId),
            layouts.ListBufferPositionsByIdsAsync,
            ct);
        var taskById = await LoadEntityLookupAsync(
            filtered.Select(c => c.StagedByTaskId),
            tasks.ListByIdsAsync,
            ct);

        return filtered.Select(c =>
        {
            itemById.TryGetValue(c.ItemId, out var item);
            var location = LookupOrNull(c.LocationId, locationById);
            var stagingBuffer = LookupOrNull(c.StagingBufferId, bufferById);
            var originalLocation = LookupOrNull(c.OriginalLocationId, locationById);
            var stagedByTask = LookupOrNull(c.StagedByTaskId, taskById);

            return MapContainer(c, item, location, stagingBuffer, originalLocation, stagedByTask);
        }).ToList();
    }

    public async Task<ContainerView?> GetContainerByIdAsync(long id, CancellationToken ct = default)
    {
        var container = await containers.GetByIdAsync(id, ct);
        if (container is null)
            return null;

        var item = await items.GetByIdAsync(container.ItemId, ct);
        var locationById = await LoadEntityLookupAsync(
            [container.LocationId, container.OriginalLocationId],
            locations.ListByIdsAsync,
            ct);
        var bufferById = await LoadEntityLookupAsync(
            [container.StagingBufferId],
            layouts.ListBufferPositionsByIdsAsync,
            ct);

        var location = LookupOrNull(container.LocationId, locationById);
        var originalLocation = LookupOrNull(container.OriginalLocationId, locationById);
        var stagingBuffer = LookupOrNull(container.StagingBufferId, bufferById);

        var stagedByTask = container.StagedByTaskId.HasValue
            ? await tasks.GetByIdAsync(container.StagedByTaskId.Value, ct)
            : null;

        return MapContainer(container, item, location, stagingBuffer, originalLocation, stagedByTask);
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
        var locationById = await LoadEntityLookupAsync(
            txList.SelectMany(t => new[] { t.FromLocationId, t.ToLocationId }),
            locations.ListByIdsAsync,
            ct);
        var bufferById = await LoadEntityLookupAsync(
            txList.SelectMany(t => new[] { t.FromBufferId, t.ToBufferId }),
            layouts.ListBufferPositionsByIdsAsync,
            ct);
        var containerById = await LoadContainerLookupAsync(containerId, txList, ct);
        var fallbackTaskByOrderNo = await LoadTransactionFallbackTasksAsync(txList, locationById, ct);

        return txList.Select(tx =>
        {
            itemById.TryGetValue(tx.ItemId, out var item);
            var containerBarcode = LookupOrNull(tx.ContainerId, containerById)?.Barcode;

            TransferTask? fallbackTask = null;
            if (IsRelocationTransactionType(tx.Type) && !string.IsNullOrWhiteSpace(tx.OrderNo))
                fallbackTaskByOrderNo.TryGetValue(tx.OrderNo, out fallbackTask);

            var fromLocCode = ResolveLocationCode(tx.FromLocationId, locationById, fallbackTask?.SourceCode);
            var toLocCode = ResolveLocationCode(tx.ToLocationId, locationById, fallbackTask?.TargetCode);
            var fromBufferCode = LookupOrNull(tx.FromBufferId, bufferById)?.Code;
            var toBufferCode = LookupOrNull(tx.ToBufferId, bufferById)?.Code;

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
                tx.OccurredAt,
                fromBufferCode,
                toBufferCode);
        }).ToList();
    }

    private static bool IsRelocationTransactionType(InventoryTransactionType type) =>
        type is InventoryTransactionType.Move
            or InventoryTransactionType.Clearance
            or InventoryTransactionType.Restore;

    private static string? ResolveLocationCode(
        long? locationId,
        IReadOnlyDictionary<long, Location> locationById,
        string? fallbackCode) =>
        locationId.HasValue
            ? (locationById.TryGetValue(locationId.Value, out var loc) ? loc.Code : fallbackCode)
            : null;

    private static TEntity? LookupOrNull<TEntity>(long? id, IReadOnlyDictionary<long, TEntity> lookup)
        where TEntity : Entity =>
        id.HasValue && lookup.TryGetValue(id.Value, out var entity) ? entity : null;

    private static async Task<Dictionary<long, TEntity>> LoadEntityLookupAsync<TEntity>(
        IEnumerable<long?> nullableIds,
        Func<IEnumerable<long>, CancellationToken, Task<IReadOnlyList<TEntity>>> batchLoader,
        CancellationToken ct)
        where TEntity : Entity
    {
        var ids = nullableIds
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        return ids.Count > 0
            ? (await batchLoader(ids, ct)).ToDictionary(e => e.Id)
            : [];
    }

    private async Task<Dictionary<string, TransferTask>> LoadTransactionFallbackTasksAsync(
        IReadOnlyList<InventoryTransaction> txList,
        IReadOnlyDictionary<long, Location> locationById,
        CancellationToken ct)
    {
        // 历史布局重建会重置 Locations 主键；仅对唯一任务匹配的移库/清障/恢复流水回溯库位编码
        var fallbackOrderNos = txList
            .Where(tx => IsRelocationTransactionType(tx.Type)
                && !string.IsNullOrWhiteSpace(tx.OrderNo)
                && ((tx.FromLocationId.HasValue && !locationById.ContainsKey(tx.FromLocationId.Value))
                    || (tx.ToLocationId.HasValue && !locationById.ContainsKey(tx.ToLocationId.Value))))
            .Select(tx => tx.OrderNo!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (fallbackOrderNos.Count == 0)
            return [];

        var matchedTasks = await tasks.ListByOrderNosAsync(fallbackOrderNos, ct);
        // 仅当 OrderNo 唯一对应 1 条 TransferTask 时才回溯 SourceCode/TargetCode，避免多明细单据错配
        return matchedTasks
            .Where(t => !string.IsNullOrWhiteSpace(t.OrderNo))
            .GroupBy(t => t.OrderNo!, StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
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

    private static ContainerView MapContainer(
        Container container,
        Item? item,
        Location? location,
        BufferPosition? stagingBuffer,
        Location? originalLocation,
        TransferTask? stagedByTask) =>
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
            container.InboundAt,
            stagingBuffer?.Code,
            originalLocation?.Code,
            stagedByTask?.TaskNo);
}
