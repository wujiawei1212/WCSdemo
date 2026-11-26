using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class DeviceStateSnapshotRepository(WcsDbContext db) : IDeviceStateSnapshotRepository
{
    public async Task<IReadOnlyList<DeviceStateSnapshot>> ListAsync(
        CancellationToken cancellationToken = default) =>
        await db.DeviceStateSnapshots
            .OrderBy(x => x.DeviceId)
            .ToListAsync(cancellationToken);

    public Task<DeviceStateSnapshot?> GetAsync(
        string deviceId,
        CancellationToken cancellationToken = default) =>
        db.DeviceStateSnapshots.FirstOrDefaultAsync(x => x.DeviceId == deviceId, cancellationToken);

    public async Task UpsertAsync(
        DeviceStateSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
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
