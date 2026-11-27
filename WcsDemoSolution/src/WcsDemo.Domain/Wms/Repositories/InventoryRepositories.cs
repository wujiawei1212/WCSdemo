namespace WcsDemo.Domain.Wms.Repositories;

/// <summary>物料仓储。</summary>
public interface IItemRepository
{
    Task<Item?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<Item?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Item>> ListAsync(CancellationToken cancellationToken = default);

    Task AddAsync(Item item, CancellationToken cancellationToken = default);
}

/// <summary>库位仓储。</summary>
public interface ILocationRepository
{
    Task<Location?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<Location?> GetByCodeAsync(string code, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Location>> ListAllAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Location>> ListByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Location>> ListByStatusAsync(
        LocationStatus status,
        CancellationToken cancellationToken = default);

    Task AddRangeAsync(IEnumerable<Location> locations, CancellationToken cancellationToken = default);

    Task RemoveAllAsync(CancellationToken cancellationToken = default);
}

/// <summary>容器仓储。</summary>
public interface IContainerRepository
{
    Task<Container?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<Container?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default);

    Task<Container?> GetByLocationAsync(long locationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Container>> ListAllAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Container>> ListByItemAsync(long itemId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Container>> ListStagedByParentTaskAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Container>> ListByStagingBufferAsync(
        long bufferPositionId,
        CancellationToken cancellationToken = default);

    Task<bool> AnyActiveAsync(CancellationToken cancellationToken = default);

    Task AddAsync(Container container, CancellationToken cancellationToken = default);
}

/// <summary>库存流水仓储。</summary>
public interface IInventoryTransactionRepository
{
    Task AddAsync(InventoryTransaction transaction, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InventoryTransaction>> ListByContainerAsync(
        long containerId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InventoryTransaction>> ListRecentAsync(
        int take,
        CancellationToken cancellationToken = default);
}
