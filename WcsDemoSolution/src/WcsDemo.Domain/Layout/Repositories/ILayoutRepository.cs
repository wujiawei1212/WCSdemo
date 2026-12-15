namespace WcsDemo.Domain.Layout.Repositories;

/// <summary>仓库与布局版本仓储。</summary>
public interface ILayoutRepository
{
    Task<Warehouse?> GetWarehouseAsync(long warehouseId, CancellationToken cancellationToken = default);

    Task<Warehouse?> GetDefaultWarehouseAsync(CancellationToken cancellationToken = default);

    Task AddWarehouseAsync(Warehouse warehouse, CancellationToken cancellationToken = default);

    /// <summary>获取最高版本号（不一定是仓库当前生效版本，回滚后当前版本可能小于最高版本）。</summary>
    Task<LayoutVersion?> GetLatestVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    /// <summary>获取仓库当前发布生效的布局版本。</summary>
    Task<LayoutVersion?> GetCurrentVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    Task<LayoutVersion?> GetVersionAsync(
        long warehouseId,
        int versionNumber,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LayoutVersion>> ListVersionsAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    Task AddVersionAsync(LayoutVersion version, CancellationToken cancellationToken = default);

    Task AddGridCellsAsync(IEnumerable<GridCell> cells, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GridCell>> ListGridCellsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    Task AddDeviceInstancesAsync(IEnumerable<DeviceInstance> devices, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DeviceInstance>> ListDeviceInstancesAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    Task AddChargingStationsAsync(
        IEnumerable<ChargingStation> stations,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChargingStation>> ListChargingStationsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    Task AddBufferPositionsAsync(
        IEnumerable<BufferPosition> buffers,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BufferPosition>> ListBufferPositionsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    /// <summary>按主键批量查询缓冲位（跨布局版本，供历史移库单与库存流水解析真实编码）。</summary>
    Task<IReadOnlyList<BufferPosition>> ListBufferPositionsByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default);
}
