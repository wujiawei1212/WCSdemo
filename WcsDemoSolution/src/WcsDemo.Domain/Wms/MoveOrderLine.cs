using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>移库单明细：一个容器的源库位与目标库位。</summary>
public sealed class MoveOrderLine : Entity
{
    private MoveOrderLine()
    {
    }

    internal MoveOrderLine(long containerId, long sourceLocationId, long targetLocationId)
    {
        if (containerId < 1 || sourceLocationId < 1 || targetLocationId < 1)
            throw new DomainException("移库明细参数无效");

        ContainerId = containerId;
        SourceLocationId = sourceLocationId;
        TargetLocationId = targetLocationId;
    }

    public long MoveOrderId { get; private set; }

    public long ContainerId { get; private set; }

    public long SourceLocationId { get; private set; }

    public long TargetLocationId { get; private set; }
}
