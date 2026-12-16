using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

/// <summary>设备状态快照仓储实现。</summary>
/// <remarks>默认保留 EF Core 变更追踪，便于 <see cref="UpsertAsync"/> 及上层服务原地更新快照后随 <c>IUnitOfWork.SaveChangesAsync</c> 统一落库。</remarks>
public sealed class DeviceStateSnapshotRepository(WcsDbContext db) : IDeviceStateSnapshotRepository
{
    /// <summary>按设备编号升序查询全部设备最新状态快照。</summary>
    public async Task<IReadOnlyList<DeviceStateSnapshot>> ListAsync(
        CancellationToken cancellationToken = default) =>
        await db.DeviceStateSnapshots
            .OrderBy(x => x.DeviceId)
            .ToListAsync(cancellationToken);

    /// <summary>按设备编号主键查询单台设备的状态快照。</summary>
    public Task<DeviceStateSnapshot?> GetAsync(
        string deviceId,
        CancellationToken cancellationToken = default) =>
        db.DeviceStateSnapshots.FirstOrDefaultAsync(x => x.DeviceId == deviceId, cancellationToken);

    /// <summary>插入或覆盖指定设备的最新状态快照（变更在工作单元提交时持久化）。</summary>
    public async Task UpsertAsync(
        DeviceStateSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        // 查询被追踪实体：不存在则新增，存在则调用领域方法原地更新，避免 Detach/Attach 冲突
        var existing = await db.DeviceStateSnapshots
            .FirstOrDefaultAsync(x => x.DeviceId == snapshot.DeviceId, cancellationToken);

        if (existing is null)
        {
            await db.DeviceStateSnapshots.AddAsync(snapshot, cancellationToken);
            return;
        }

        existing.Update(
            snapshot.State,
            snapshot.BatteryLevel,
            snapshot.Row,
            snapshot.Column,
            snapshot.Layer,
            snapshot.IsLoaded,
            snapshot.InHoist,
            snapshot.HoistId,
            snapshot.ChargingState,
            snapshot.Kind);
    }
}
