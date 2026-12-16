using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

/// <summary>仓库布局版本与拓扑要素仓储实现。</summary>
/// <remarks>所有查询保留 EF Core 变更追踪，便于发布/切换版本时直接修改 <see cref="Warehouse"/> 指针并随工作单元统一落库。</remarks>
public sealed class LayoutRepository(WcsDbContext db) : ILayoutRepository
{
    /// <summary>按主键查询仓库。</summary>
    public Task<Warehouse?> GetWarehouseAsync(
        long warehouseId,
        CancellationToken cancellationToken = default) =>
        db.Warehouses.FirstOrDefaultAsync(x => x.Id == warehouseId, cancellationToken);

    /// <summary>获取默认仓库（当前系统按单仓库约定取主键最小记录）。</summary>
    public Task<Warehouse?> GetDefaultWarehouseAsync(CancellationToken cancellationToken = default) =>
        db.Warehouses.OrderBy(x => x.Id).FirstOrDefaultAsync(cancellationToken);

    /// <summary>新增仓库记录。</summary>
    public async Task AddWarehouseAsync(Warehouse warehouse, CancellationToken cancellationToken = default) =>
        await db.Warehouses.AddAsync(warehouse, cancellationToken);

    /// <summary>获取指定仓库版本号最大的一条布局版本（未必是当前激活版本）。</summary>
    public Task<LayoutVersion?> GetLatestVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default) =>
        db.LayoutVersions
            .Where(x => x.WarehouseId == warehouseId)
            .OrderByDescending(x => x.VersionNumber)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>根据仓库当前激活版本号 <c>CurrentVersionNumber</c> 获取正在生效的布局版本；未发布过有效版本时返回 <c>null</c>。</summary>
    public async Task<LayoutVersion?> GetCurrentVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default)
    {
        var warehouse = await db.Warehouses.FirstOrDefaultAsync(x => x.Id == warehouseId, cancellationToken);
        // CurrentVersionNumber <= 0 表示该仓库尚未发布或激活任何布局版本
        if (warehouse is null || warehouse.CurrentVersionNumber <= 0)
            return null;

        return await db.LayoutVersions.FirstOrDefaultAsync(
            x => x.WarehouseId == warehouseId && x.VersionNumber == warehouse.CurrentVersionNumber,
            cancellationToken);
    }

    /// <summary>按仓库主键与版本号精确查询指定布局版本。</summary>
    public Task<LayoutVersion?> GetVersionAsync(
        long warehouseId,
        int versionNumber,
        CancellationToken cancellationToken = default) =>
        db.LayoutVersions.FirstOrDefaultAsync(
            x => x.WarehouseId == warehouseId && x.VersionNumber == versionNumber,
            cancellationToken);

    /// <summary>按版本号倒序查询指定仓库的全部布局版本。</summary>
    public async Task<IReadOnlyList<LayoutVersion>> ListVersionsAsync(
        long warehouseId,
        CancellationToken cancellationToken = default) =>
        await db.LayoutVersions
            .Where(x => x.WarehouseId == warehouseId)
            .OrderByDescending(x => x.VersionNumber)
            .ToListAsync(cancellationToken);

    /// <summary>新增布局版本记录。</summary>
    public async Task AddVersionAsync(
        LayoutVersion version,
        CancellationToken cancellationToken = default) =>
        await db.LayoutVersions.AddAsync(version, cancellationToken);

    /// <summary>批量添加网格单元拓扑。</summary>
    public async Task AddGridCellsAsync(
        IEnumerable<GridCell> cells,
        CancellationToken cancellationToken = default) =>
        await db.GridCells.AddRangeAsync(cells, cancellationToken);

    /// <summary>按层/行/列升序查询指定布局版本的全部网格单元。</summary>
    public async Task<IReadOnlyList<GridCell>> ListGridCellsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default) =>
        await db.GridCells
            .Where(x => x.LayoutVersionId == layoutVersionId)
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    /// <summary>批量添加设备实例配置。</summary>
    public async Task AddDeviceInstancesAsync(
        IEnumerable<DeviceInstance> devices,
        CancellationToken cancellationToken = default) =>
        await db.DeviceInstances.AddRangeAsync(devices, cancellationToken);

    /// <summary>按监听端口与设备编号升序查询指定布局版本的全部设备实例。</summary>
    public async Task<IReadOnlyList<DeviceInstance>> ListDeviceInstancesAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default) =>
        await db.DeviceInstances
            .Where(x => x.LayoutVersionId == layoutVersionId)
            .OrderBy(x => x.Port).ThenBy(x => x.DeviceId)
            .ToListAsync(cancellationToken);

    /// <summary>批量添加充电桩点位。</summary>
    public async Task AddChargingStationsAsync(
        IEnumerable<ChargingStation> stations,
        CancellationToken cancellationToken = default) =>
        await db.ChargingStations.AddRangeAsync(stations, cancellationToken);

    /// <summary>按层/行/列升序查询指定布局版本的全部充电桩。</summary>
    public async Task<IReadOnlyList<ChargingStation>> ListChargingStationsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default) =>
        await db.ChargingStations
            .Where(x => x.LayoutVersionId == layoutVersionId)
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    /// <summary>批量添加缓存位点位。</summary>
    public async Task AddBufferPositionsAsync(
        IEnumerable<BufferPosition> buffers,
        CancellationToken cancellationToken = default) =>
        await db.BufferPositions.AddRangeAsync(buffers, cancellationToken);

    /// <summary>按层/行/列升序查询指定布局版本的全部缓存位。</summary>
    public async Task<IReadOnlyList<BufferPosition>> ListBufferPositionsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default) =>
        await db.BufferPositions
            .Where(x => x.LayoutVersionId == layoutVersionId)
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    /// <summary>跨布局版本按主键集合批量查询缓存位，避免展示历史/跨版本单据与库存流水时产生 N+1 查询。</summary>
    public async Task<IReadOnlyList<BufferPosition>> ListBufferPositionsByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default)
    {
        // 去重并在空集合时短路，避免生成空 IN 谓词；故意不限定 LayoutVersionId 以兼容历史版本引用
        var idSet = ids.ToHashSet();
        if (idSet.Count == 0)
            return [];

        return await db.BufferPositions
            .Where(x => idSet.Contains(x.Id))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }
}
