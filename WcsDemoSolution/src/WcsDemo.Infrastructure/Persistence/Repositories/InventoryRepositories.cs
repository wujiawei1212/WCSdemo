using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class ItemRepository(WcsDbContext db) : IItemRepository
{
    public Task<Item?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.Items.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<Item?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default) =>
        db.Items.FirstOrDefaultAsync(x => x.Sku == sku, cancellationToken);

    public async Task<IReadOnlyList<Item>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.Items
            .OrderBy(x => x.Sku)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(Item item, CancellationToken cancellationToken = default) =>
        await db.Items.AddAsync(item, cancellationToken);
}

public sealed class LocationRepository(WcsDbContext db) : ILocationRepository
{
    public Task<Location?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.Locations.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<Location?> GetByCodeAsync(string code, CancellationToken cancellationToken = default) =>
        db.Locations.FirstOrDefaultAsync(x => x.Code == code, cancellationToken);

    public async Task<IReadOnlyList<Location>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await db.Locations
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Location>> ListByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default)
    {
        var idSet = ids.ToHashSet();
        if (idSet.Count == 0)
            return [];

        return await db.Locations
            .Where(x => idSet.Contains(x.Id))
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Location>> ListByStatusAsync(
        LocationStatus status,
        CancellationToken cancellationToken = default) =>
        await db.Locations
            .Where(x => x.Status == status)
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    public async Task AddRangeAsync(
        IEnumerable<Location> locations,
        CancellationToken cancellationToken = default) =>
        await db.Locations.AddRangeAsync(locations, cancellationToken);

    public async Task RemoveAllAsync(CancellationToken cancellationToken = default) =>
        db.Locations.RemoveRange(await db.Locations.ToListAsync(cancellationToken));
}

public sealed class ContainerRepository(WcsDbContext db) : IContainerRepository
{
    public Task<Container?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.Containers.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<Container?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default) =>
        db.Containers.FirstOrDefaultAsync(x => x.Barcode == barcode, cancellationToken);

    public Task<Container?> GetByLocationAsync(long locationId, CancellationToken cancellationToken = default) =>
        db.Containers.FirstOrDefaultAsync(x => x.LocationId == locationId, cancellationToken);

    public async Task<IReadOnlyList<Container>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await db.Containers
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Container>> ListByItemAsync(
        long itemId,
        CancellationToken cancellationToken = default) =>
        await db.Containers
            .Where(x => x.ItemId == itemId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Container>> ListStagedByParentTaskAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default) =>
        await db.Containers
            .Where(x => x.Status == ContainerStatus.Staged && x.StagedByTaskId == parentTaskId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Container>> ListByStagingBufferAsync(
        long bufferPositionId,
        CancellationToken cancellationToken = default) =>
        await db.Containers
            .Where(x => x.Status == ContainerStatus.Staged && x.StagingBufferId == bufferPositionId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public Task<bool> AnyActiveAsync(CancellationToken cancellationToken = default) =>
        db.Containers.AnyAsync(x => x.Status != ContainerStatus.Outbound, cancellationToken);

    public async Task AddAsync(Container container, CancellationToken cancellationToken = default) =>
        await db.Containers.AddAsync(container, cancellationToken);
}

public sealed class InventoryTransactionRepository(WcsDbContext db) : IInventoryTransactionRepository
{
    public async Task AddAsync(
        InventoryTransaction transaction,
        CancellationToken cancellationToken = default) =>
        await db.InventoryTransactions.AddAsync(transaction, cancellationToken);

    public async Task<IReadOnlyList<InventoryTransaction>> ListByContainerAsync(
        long containerId,
        CancellationToken cancellationToken = default) =>
        await db.InventoryTransactions
            .Where(x => x.ContainerId == containerId)
            .OrderByDescending(x => x.OccurredAt)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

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
