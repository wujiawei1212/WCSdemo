namespace WcsDemo.Domain.Layout.Repositories;

/// <summary>仓库与布局版本仓储。</summary>
public interface ILayoutRepository
{
    Task<Warehouse?> GetWarehouseAsync(long warehouseId, CancellationToken cancellationToken = default);

    Task<LayoutVersion?> GetLatestVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    Task<LayoutVersion?> GetVersionAsync(
        long warehouseId,
        int versionNumber,
        CancellationToken cancellationToken = default);

    Task AddVersionAsync(LayoutVersion version, CancellationToken cancellationToken = default);
}
