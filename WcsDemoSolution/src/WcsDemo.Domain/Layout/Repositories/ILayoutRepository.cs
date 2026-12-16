namespace WcsDemo.Domain.Layout.Repositories;

/// <summary>仓库与布局版本仓储。</summary>
public interface ILayoutRepository
{
    /// <summary>按主键获取仓库。</summary>
    Task<Warehouse?> GetWarehouseAsync(long warehouseId, CancellationToken cancellationToken = default);

    /// <summary>获取默认仓库（单仓场景下取首条仓库记录）。</summary>
    Task<Warehouse?> GetDefaultWarehouseAsync(CancellationToken cancellationToken = default);

    /// <summary>新增仓库。</summary>
    Task AddWarehouseAsync(Warehouse warehouse, CancellationToken cancellationToken = default);

    /// <summary>获取最高版本号（不一定是仓库当前生效版本，回滚后当前版本可能小于最高版本）。</summary>
    Task<LayoutVersion?> GetLatestVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    /// <summary>获取仓库当前发布生效的布局版本。</summary>
    Task<LayoutVersion?> GetCurrentVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    /// <summary>按仓库与版本号获取指定布局版本。</summary>
    Task<LayoutVersion?> GetVersionAsync(
        long warehouseId,
        int versionNumber,
        CancellationToken cancellationToken = default);

    /// <summary>按版本号降序或升序列出仓库的全部历史布局版本。</summary>
    Task<IReadOnlyList<LayoutVersion>> ListVersionsAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    /// <summary>新增布局版本记录。</summary>
    Task AddVersionAsync(LayoutVersion version, CancellationToken cancellationToken = default);

    /// <summary>批量写入网格单元。</summary>
    Task AddGridCellsAsync(IEnumerable<GridCell> cells, CancellationToken cancellationToken = default);

    /// <summary>查询指定布局版本下的全部网格单元。</summary>
    Task<IReadOnlyList<GridCell>> ListGridCellsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    /// <summary>批量写入设备实例。</summary>
    Task AddDeviceInstancesAsync(IEnumerable<DeviceInstance> devices, CancellationToken cancellationToken = default);

    /// <summary>查询指定布局版本下的全部设备实例。</summary>
    Task<IReadOnlyList<DeviceInstance>> ListDeviceInstancesAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    /// <summary>批量写入充电桩。</summary>
    Task AddChargingStationsAsync(
        IEnumerable<ChargingStation> stations,
        CancellationToken cancellationToken = default);

    /// <summary>查询指定布局版本下的全部充电桩。</summary>
    Task<IReadOnlyList<ChargingStation>> ListChargingStationsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    /// <summary>批量写入缓冲位。</summary>
    Task AddBufferPositionsAsync(
        IEnumerable<BufferPosition> buffers,
        CancellationToken cancellationToken = default);

    /// <summary>查询指定布局版本下的全部缓冲位。</summary>
    Task<IReadOnlyList<BufferPosition>> ListBufferPositionsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    /// <summary>按主键批量查询缓冲位（跨布局版本，供历史移库单与库存流水解析真实编码）。</summary>
    Task<IReadOnlyList<BufferPosition>> ListBufferPositionsByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default);
}
