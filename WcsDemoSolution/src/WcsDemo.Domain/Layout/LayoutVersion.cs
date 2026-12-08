using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局版本快照（可回滚）。</summary>
public sealed class LayoutVersion : Entity
{
    private LayoutVersion()
    {
    }

    public LayoutVersion(long warehouseId, int versionNumber, string snapshotJson)
    {
        if (warehouseId < 1)
            throw new DomainException("布局版本必须关联仓库");
        if (versionNumber < 1)
            throw new DomainException("布局版本号必须大于 0");
        if (string.IsNullOrWhiteSpace(snapshotJson))
            throw new DomainException("布局快照不能为空");

        WarehouseId = warehouseId;
        VersionNumber = versionNumber;
        SnapshotJson = snapshotJson;
        PublishedAt = BeijingTime.Now;
    }

    public long WarehouseId { get; private set; }

    public int VersionNumber { get; private set; }

    public string SnapshotJson { get; private set; } = null!;

    public DateTime PublishedAt { get; private set; }
}
