using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class LayoutRepository(WcsDbContext db) : ILayoutRepository
{
    public Task<Warehouse?> GetWarehouseAsync(
        long warehouseId,
        CancellationToken cancellationToken = default) =>
        db.Warehouses.FirstOrDefaultAsync(x => x.Id == warehouseId, cancellationToken);

    public Task<Warehouse?> GetDefaultWarehouseAsync(CancellationToken cancellationToken = default) =>
        db.Warehouses.OrderBy(x => x.Id).FirstOrDefaultAsync(cancellationToken);

    public async Task AddWarehouseAsync(Warehouse warehouse, CancellationToken cancellationToken = default) =>
        await db.Warehouses.AddAsync(warehouse, cancellationToken);

    public Task<LayoutVersion?> GetLatestVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default) =>
        db.LayoutVersions
            .Where(x => x.WarehouseId == warehouseId)
            .OrderByDescending(x => x.VersionNumber)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<LayoutVersion?> GetCurrentVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default)
    {
        var warehouse = await db.Warehouses.FirstOrDefaultAsync(x => x.Id == warehouseId, cancellationToken);
        if (warehouse is null || warehouse.CurrentVersionNumber <= 0)
            return null;

        return await db.LayoutVersions.FirstOrDefaultAsync(
            x => x.WarehouseId == warehouseId && x.VersionNumber == warehouse.CurrentVersionNumber,
            cancellationToken);
    }

    public Task<LayoutVersion?> GetVersionAsync(
        long warehouseId,
        int versionNumber,
        CancellationToken cancellationToken = default) =>
        db.LayoutVersions.FirstOrDefaultAsync(
            x => x.WarehouseId == warehouseId && x.VersionNumber == versionNumber,
            cancellationToken);

    public async Task<IReadOnlyList<LayoutVersion>> ListVersionsAsync(
        long warehouseId,
        CancellationToken cancellationToken = default) =>
        await db.LayoutVersions
            .Where(x => x.WarehouseId == warehouseId)
            .OrderByDescending(x => x.VersionNumber)
            .ToListAsync(cancellationToken);

    public async Task AddVersionAsync(
        LayoutVersion version,
        CancellationToken cancellationToken = default) =>
        await db.LayoutVersions.AddAsync(version, cancellationToken);

    public async Task AddGridCellsAsync(
        IEnumerable<GridCell> cells,
        CancellationToken cancellationToken = default) =>
        await db.GridCells.AddRangeAsync(cells, cancellationToken);

    public async Task<IReadOnlyList<GridCell>> ListGridCellsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default) =>
        await db.GridCells
            .Where(x => x.LayoutVersionId == layoutVersionId)
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    public async Task AddDeviceInstancesAsync(
        IEnumerable<DeviceInstance> devices,
        CancellationToken cancellationToken = default) =>
        await db.DeviceInstances.AddRangeAsync(devices, cancellationToken);

    public async Task<IReadOnlyList<DeviceInstance>> ListDeviceInstancesAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default) =>
        await db.DeviceInstances
            .Where(x => x.LayoutVersionId == layoutVersionId)
            .OrderBy(x => x.Port).ThenBy(x => x.DeviceId)
            .ToListAsync(cancellationToken);

    public async Task AddChargingStationsAsync(
        IEnumerable<ChargingStation> stations,
        CancellationToken cancellationToken = default) =>
        await db.ChargingStations.AddRangeAsync(stations, cancellationToken);

    public async Task<IReadOnlyList<ChargingStation>> ListChargingStationsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default) =>
        await db.ChargingStations
            .Where(x => x.LayoutVersionId == layoutVersionId)
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    public async Task AddBufferPositionsAsync(
        IEnumerable<BufferPosition> buffers,
        CancellationToken cancellationToken = default) =>
        await db.BufferPositions.AddRangeAsync(buffers, cancellationToken);

    public async Task<IReadOnlyList<BufferPosition>> ListBufferPositionsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default) =>
        await db.BufferPositions
            .Where(x => x.LayoutVersionId == layoutVersionId)
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<BufferPosition>> ListBufferPositionsByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default)
    {
        var idSet = ids.ToHashSet();
        if (idSet.Count == 0)
            return [];

        return await db.BufferPositions
            .Where(x => idSet.Contains(x.Id))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }
}
