using WcsDemo.Domain.Wms;

namespace WcsDemo.Wms.Services;

/// <summary>出库整托分配候选（容器与所在库位配对）。</summary>
public sealed record OutboundAllocationCandidate(Container Container, Location Location);

/// <summary>出库单明细整托库存分配策略。</summary>
public interface IOutboundAllocationStrategy
{
    /// <summary>为单条出库明细从候选中择优选择一托未占用的在库容器；无匹配时返回 <see langword="null"/>。</summary>
    /// <param name="line">待分配的出库单明细。</param>
    /// <param name="candidates">当前在库容器与已占用库位配对列表。</param>
    /// <param name="usedContainerIds">同一出库单前置明细已预留的容器主键集合，防止重复分配。</param>
    /// <param name="usedLocationIds">同一出库单前置明细已预留的库位主键集合。</param>
    /// <returns>匹配的整托候选；无精确整托匹配时返回 <see langword="null"/>。</returns>
    OutboundAllocationCandidate? SelectForLine(
        OutboundOrderLine line,
        IReadOnlyList<OutboundAllocationCandidate> candidates,
        IReadOnlySet<long> usedContainerIds,
        IReadOnlySet<long> usedLocationIds);
}
