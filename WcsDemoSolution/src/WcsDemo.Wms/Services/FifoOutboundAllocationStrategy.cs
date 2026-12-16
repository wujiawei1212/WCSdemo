using WcsDemo.Domain.Wms;

namespace WcsDemo.Wms.Services;

/// <summary>
/// 先进先出（FIFO）出库整托分配策略：
/// 按入库时间升序 → 批次号（Ordinal）升序 → 层/排/列升序 → 容器主键升序择优。
/// </summary>
public sealed class FifoOutboundAllocationStrategy : IOutboundAllocationStrategy
{
    /// <summary>按 FIFO 顺序精确匹配整托库存（容器数量必须与明细数量相等，且跳过同单已预留容器与库位）。</summary>
    public OutboundAllocationCandidate? SelectForLine(
        OutboundOrderLine line,
        IReadOnlyList<OutboundAllocationCandidate> candidates,
        IReadOnlySet<long> usedContainerIds,
        IReadOnlySet<long> usedLocationIds)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(usedContainerIds);
        ArgumentNullException.ThrowIfNull(usedLocationIds);

        // 仅支持整托精确匹配（Quantity == line.Quantity），不拆托拣选
        return candidates
            .Where(c =>
                c.Container.Status == ContainerStatus.InStock
                && c.Container.ItemId == line.ItemId
                && c.Container.Quantity == line.Quantity
                && !usedContainerIds.Contains(c.Container.Id)
                && !usedLocationIds.Contains(c.Location.Id))
            .OrderBy(c => c.Container.InboundAt)
            .ThenBy(c => c.Container.BatchNo, StringComparer.Ordinal)
            .ThenBy(c => c.Location.Layer)
            .ThenBy(c => c.Location.Row)
            .ThenBy(c => c.Location.Column)
            .ThenBy(c => c.Container.Id)
            .FirstOrDefault();
    }
}
