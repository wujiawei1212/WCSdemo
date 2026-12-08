using WcsDemo.Domain.Wms;

namespace WcsDemo.Wms.Services;

/// <summary>出库整托分配候选（容器与所在库位配对）。</summary>
public sealed record OutboundAllocationCandidate(Container Container, Location Location);

/// <summary>出库单明细整托库存分配策略。</summary>
public interface IOutboundAllocationStrategy
{
    /// <summary>为单条出库明细从候选中择优选择一托未占用的在库容器；无匹配时返回 null。</summary>
    OutboundAllocationCandidate? SelectForLine(
        OutboundOrderLine line,
        IReadOnlyList<OutboundAllocationCandidate> candidates,
        IReadOnlySet<long> usedContainerIds,
        IReadOnlySet<long> usedLocationIds);
}
