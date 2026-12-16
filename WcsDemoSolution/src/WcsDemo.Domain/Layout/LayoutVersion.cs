using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局版本快照（可回滚）。</summary>
public sealed class LayoutVersion : Entity
{
    private LayoutVersion()
    {
    }

    /// <summary>创建已发布的布局版本快照。</summary>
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

    /// <summary>递增版本号（从 1 开始）。</summary>
    public int VersionNumber { get; private set; }

    /// <summary>完整布局配置 JSON 快照，用于版本查看与回滚重建。</summary>
    public string SnapshotJson { get; private set; } = null!;

    /// <summary>版本发布时间（北京时间 UTC+8）。</summary>
    public DateTime PublishedAt { get; private set; }
}
