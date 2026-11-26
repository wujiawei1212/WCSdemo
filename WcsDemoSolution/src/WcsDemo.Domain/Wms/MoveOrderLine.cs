using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>移库单明细：区分库位与缓冲位，避免跨表主键冲突。</summary>
public sealed class MoveOrderLine : Entity
{
    private MoveOrderLine()
    {
    }

    internal MoveOrderLine(
        long containerId,
        long? sourceLocationId,
        long? sourceBufferId,
        long? targetLocationId,
        long? targetBufferId)
    {
        if (containerId < 1)
            throw new DomainException("移库明细必须指定有效容器");
        if (!(sourceLocationId.HasValue ^ sourceBufferId.HasValue))
            throw new DomainException("移库起点必须且只能指定库位或缓冲位之一");
        if (!(targetLocationId.HasValue ^ targetBufferId.HasValue))
            throw new DomainException("移库终点必须且只能指定库位或缓冲位之一");
        if (sourceLocationId is < 1 || sourceBufferId is < 1 || targetLocationId is < 1 || targetBufferId is < 1)
            throw new DomainException("移库明细坐标编号无效");
        if ((sourceLocationId is not null && sourceLocationId == targetLocationId)
            || (sourceBufferId is not null && sourceBufferId == targetBufferId))
            throw new DomainException("移库起点与终点不能相同");

        ContainerId = containerId;
        SourceLocationId = sourceLocationId;
        SourceBufferId = sourceBufferId;
        TargetLocationId = targetLocationId;
        TargetBufferId = targetBufferId;
    }

    public long MoveOrderId { get; private set; }

    public long ContainerId { get; private set; }

    public long? SourceLocationId { get; private set; }

    public long? SourceBufferId { get; private set; }

    public long? TargetLocationId { get; private set; }

    public long? TargetBufferId { get; private set; }
}
