namespace WcsDemo.Domain.Wcs.Repositories;

/// <summary>设备状态快照仓储（每台设备一行）。</summary>
public interface IDeviceStateSnapshotRepository
{
    /// <summary>列出全部设备最新状态快照。</summary>
    Task<IReadOnlyList<DeviceStateSnapshot>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>按设备编号查询最新状态快照。</summary>
    Task<DeviceStateSnapshot?> GetAsync(string deviceId, CancellationToken cancellationToken = default);

    /// <summary>不存在则插入；已存在则用传入快照覆盖其状态字段。</summary>
    Task UpsertAsync(DeviceStateSnapshot snapshot, CancellationToken cancellationToken = default);
}
