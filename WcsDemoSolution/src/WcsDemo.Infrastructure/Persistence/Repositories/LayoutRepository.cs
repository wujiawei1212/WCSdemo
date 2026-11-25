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

    public Task<LayoutVersion?> GetLatestVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default) =>
        db.LayoutVersions
            .Where(x => x.WarehouseId == warehouseId)
            .OrderByDescending(x => x.VersionNumber)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<LayoutVersion?> GetVersionAsync(
        long warehouseId,
        int versionNumber,
        CancellationToken cancellationToken = default) =>
        db.LayoutVersions.FirstOrDefaultAsync(
            x => x.WarehouseId == warehouseId && x.VersionNumber == versionNumber,
            cancellationToken);

    public async Task AddVersionAsync(
        LayoutVersion version,
        CancellationToken cancellationToken = default) =>
        await db.LayoutVersions.AddAsync(version, cancellationToken);
}
