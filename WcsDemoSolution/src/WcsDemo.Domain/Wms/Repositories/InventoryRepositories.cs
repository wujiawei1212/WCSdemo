namespace WcsDemo.Domain.Wms.Repositories;

/// <summary>物料仓储。</summary>
public interface IItemRepository
{
    /// <summary>按主键查询物料。</summary>
    Task<Item?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按 SKU 精确查询物料。</summary>
    Task<Item?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default);

    /// <summary>列出全部物料。</summary>
    Task<IReadOnlyList<Item>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>新增物料。</summary>
    Task AddAsync(Item item, CancellationToken cancellationToken = default);
}

/// <summary>库位仓储。</summary>
public interface ILocationRepository
{
    /// <summary>按主键查询库位。</summary>
    Task<Location?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按库位编码查询库位。</summary>
    Task<Location?> GetByCodeAsync(string code, CancellationToken cancellationToken = default);

    /// <summary>列出全部库位。</summary>
    Task<IReadOnlyList<Location>> ListAllAsync(CancellationToken cancellationToken = default);

    /// <summary>按主键批量查询库位。</summary>
    Task<IReadOnlyList<Location>> ListByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default);

    /// <summary>按库位状态筛选查询库位列表。</summary>
    Task<IReadOnlyList<Location>> ListByStatusAsync(
        LocationStatus status,
        CancellationToken cancellationToken = default);

    /// <summary>批量新增库位（布局发布重建时使用）。</summary>
    Task AddRangeAsync(IEnumerable<Location> locations, CancellationToken cancellationToken = default);

    /// <summary>清空全部库位记录（仅限无在库库存与活跃任务时重建布局）。</summary>
    Task RemoveAllAsync(CancellationToken cancellationToken = default);
}

/// <summary>容器仓储。</summary>
public interface IContainerRepository
{
    /// <summary>按主键查询容器。</summary>
    Task<Container?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按条码查询容器。</summary>
    Task<Container?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default);

    /// <summary>查询当前位于指定库位的容器。</summary>
    Task<Container?> GetByLocationAsync(long locationId, CancellationToken cancellationToken = default);

    /// <summary>列出全部容器（含历史已出库记录）。</summary>
    Task<IReadOnlyList<Container>> ListAllAsync(CancellationToken cancellationToken = default);

    /// <summary>按物料编号查询在库/暂存容器。</summary>
    Task<IReadOnlyList<Container>> ListByItemAsync(long itemId, CancellationToken cancellationToken = default);

    /// <summary>查询由指定父任务触发清障暂存的容器列表（用于触发恢复归位）。</summary>
    Task<IReadOnlyList<Container>> ListStagedByParentTaskAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default);

    /// <summary>查询当前暂存在指定缓冲位的容器列表（用于校验缓冲位容量）。</summary>
    Task<IReadOnlyList<Container>> ListByStagingBufferAsync(
        long bufferPositionId,
        CancellationToken cancellationToken = default);

    /// <summary>是否存在未出库的活跃容器（在库、暂存或移库途中）。</summary>
    Task<bool> AnyActiveAsync(CancellationToken cancellationToken = default);

    /// <summary>新增容器。</summary>
    Task AddAsync(Container container, CancellationToken cancellationToken = default);
}

/// <summary>库存流水仓储。</summary>
public interface IInventoryTransactionRepository
{
    /// <summary>写入一条库存流水记录。</summary>
    Task AddAsync(InventoryTransaction transaction, CancellationToken cancellationToken = default);

    /// <summary>按容器查询关联库存流水。</summary>
    Task<IReadOnlyList<InventoryTransaction>> ListByContainerAsync(
        long containerId,
        CancellationToken cancellationToken = default);

    /// <summary>按时间倒序查询最近指定条数的库存流水。</summary>
    Task<IReadOnlyList<InventoryTransaction>> ListRecentAsync(
        int take,
        CancellationToken cancellationToken = default);
}
