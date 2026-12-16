using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

/// <summary>物料主数据仓储实现。</summary>
public sealed class ItemRepository(WcsDbContext db) : IItemRepository
{
    /// <summary>按主键查询物料。</summary>
    public Task<Item?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.Items.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    /// <summary>按 SKU 编码查询物料。</summary>
    public Task<Item?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default) =>
        db.Items.FirstOrDefaultAsync(x => x.Sku == sku, cancellationToken);

    /// <summary>按 SKU 升序查询全部物料。</summary>
    public async Task<IReadOnlyList<Item>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.Items
            .OrderBy(x => x.Sku)
            .ToListAsync(cancellationToken);

    /// <summary>新增物料主数据。</summary>
    public async Task AddAsync(Item item, CancellationToken cancellationToken = default) =>
        await db.Items.AddAsync(item, cancellationToken);
}

/// <summary>货位仓储实现。</summary>
/// <remarks>列表查询默认保持变更追踪并按三维坐标 <c>(Layer, Row, Column)</c> 排序，以便货位分配与界面展示顺序稳定。</remarks>
public sealed class LocationRepository(WcsDbContext db) : ILocationRepository
{
    /// <summary>按主键查询货位。</summary>
    public Task<Location?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.Locations.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    /// <summary>按货位编码查询货位。</summary>
    public Task<Location?> GetByCodeAsync(string code, CancellationToken cancellationToken = default) =>
        db.Locations.FirstOrDefaultAsync(x => x.Code == code, cancellationToken);

    /// <summary>按层/行/列升序查询全部货位。</summary>
    public async Task<IReadOnlyList<Location>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await db.Locations
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    /// <summary>按货位主键集合批量查询货位，消除逐条查询造成的 N+1 往返。</summary>
    public async Task<IReadOnlyList<Location>> ListByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default)
    {
        // 先去重并在空集合时直接短路，避免发出无效的空 IN 查询
        var idSet = ids.ToHashSet();
        if (idSet.Count == 0)
            return [];

        return await db.Locations
            .Where(x => idSet.Contains(x.Id))
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);
    }

    /// <summary>按货位状态筛选货位列表。</summary>
    public async Task<IReadOnlyList<Location>> ListByStatusAsync(
        LocationStatus status,
        CancellationToken cancellationToken = default) =>
        await db.Locations
            .Where(x => x.Status == status)
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    /// <summary>批量新增货位。</summary>
    public async Task AddRangeAsync(
        IEnumerable<Location> locations,
        CancellationToken cancellationToken = default) =>
        await db.Locations.AddRangeAsync(locations, cancellationToken);

    /// <summary>清空全部货位记录（用于无活动库存/任务时重建布局）。</summary>
    public async Task RemoveAllAsync(CancellationToken cancellationToken = default) =>
        db.Locations.RemoveRange(await db.Locations.ToListAsync(cancellationToken));
}

/// <summary>容器库存仓储实现。</summary>
/// <remarks>所有查询保留 EF Core 变更追踪，供出入库、移库及接驳暂存流转直接更新容器状态后提交。</remarks>
public sealed class ContainerRepository(WcsDbContext db) : IContainerRepository
{
    /// <summary>按主键查询容器。</summary>
    public Task<Container?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.Containers.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    /// <summary>按容器条码查询容器。</summary>
    public Task<Container?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default) =>
        db.Containers.FirstOrDefaultAsync(x => x.Barcode == barcode, cancellationToken);

    /// <summary>查询当前绑定在指定货位上的容器。</summary>
    public Task<Container?> GetByLocationAsync(long locationId, CancellationToken cancellationToken = default) =>
        db.Containers.FirstOrDefaultAsync(x => x.LocationId == locationId, cancellationToken);

    /// <summary>按主键升序查询全部容器。</summary>
    public async Task<IReadOnlyList<Container>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await db.Containers
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>按物料主键查询关联容器。</summary>
    public async Task<IReadOnlyList<Container>> ListByItemAsync(
        long itemId,
        CancellationToken cancellationToken = default) =>
        await db.Containers
            .Where(x => x.ItemId == itemId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>查询指定复合父任务当前暂存在接驳缓存位中的容器。</summary>
    public async Task<IReadOnlyList<Container>> ListStagedByParentTaskAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default) =>
        await db.Containers
            .Where(x => x.Status == ContainerStatus.Staged && x.StagedByTaskId == parentTaskId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>查询当前暂存在指定缓存位上的容器。</summary>
    public async Task<IReadOnlyList<Container>> ListByStagingBufferAsync(
        long bufferPositionId,
        CancellationToken cancellationToken = default) =>
        await db.Containers
            .Where(x => x.Status == ContainerStatus.Staged && x.StagingBufferId == bufferPositionId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>检查是否存在尚未出库（含入库中、在库、暂存中、锁定中）的活动容器，用作布局重建前置守卫。</summary>
    public Task<bool> AnyActiveAsync(CancellationToken cancellationToken = default) =>
        db.Containers.AnyAsync(x => x.Status != ContainerStatus.Outbound, cancellationToken);

    /// <summary>新增容器。</summary>
    public async Task AddAsync(Container container, CancellationToken cancellationToken = default) =>
        await db.Containers.AddAsync(container, cancellationToken);
}

/// <summary>库存流水仓储实现。</summary>
public sealed class InventoryTransactionRepository(WcsDbContext db) : IInventoryTransactionRepository
{
    /// <summary>追加一条库存流水记录。</summary>
    public async Task AddAsync(
        InventoryTransaction transaction,
        CancellationToken cancellationToken = default) =>
        await db.InventoryTransactions.AddAsync(transaction, cancellationToken);

    /// <summary>按发生时间倒序查询指定容器的全部库存流水。</summary>
    public async Task<IReadOnlyList<InventoryTransaction>> ListByContainerAsync(
        long containerId,
        CancellationToken cancellationToken = default) =>
        await db.InventoryTransactions
            .Where(x => x.ContainerId == containerId)
            .OrderByDescending(x => x.OccurredAt)
            // Id 作为同微秒时间戳下的稳定次级排序键
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>按发生时间倒序查询最近的库存流水记录。</summary>
    /// <param name="take">返回条数上限，必须大于 0。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按时间及主键倒序排列的流水列表。</returns>
    public async Task<IReadOnlyList<InventoryTransaction>> ListRecentAsync(
        int take,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(take, 0);

        return await db.InventoryTransactions
            .OrderByDescending(x => x.OccurredAt)
            .ThenByDescending(x => x.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }
}
