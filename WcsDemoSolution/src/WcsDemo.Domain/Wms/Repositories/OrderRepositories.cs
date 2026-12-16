namespace WcsDemo.Domain.Wms.Repositories;

/// <summary>入库单仓储。</summary>
public interface IInboundOrderRepository
{
    /// <summary>按主键查询入库单（含明细）。</summary>
    Task<InboundOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按入库单号查询入库单（含明细）。</summary>
    Task<InboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default);

    /// <summary>按可选状态列出入库单。</summary>
    Task<IReadOnlyList<InboundOrder>> ListAsync(
        InboundOrderStatus? status = null,
        CancellationToken cancellationToken = default);

    /// <summary>新增入库单。</summary>
    Task AddAsync(InboundOrder order, CancellationToken cancellationToken = default);
}

/// <summary>出库单仓储。</summary>
public interface IOutboundOrderRepository
{
    /// <summary>按主键查询出库单（含明细）。</summary>
    Task<OutboundOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按出库单号查询出库单（含明细）。</summary>
    Task<OutboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default);

    /// <summary>按可选状态列出出库单。</summary>
    Task<IReadOnlyList<OutboundOrder>> ListAsync(
        OutboundOrderStatus? status = null,
        CancellationToken cancellationToken = default);

    /// <summary>新增出库单。</summary>
    Task AddAsync(OutboundOrder order, CancellationToken cancellationToken = default);
}
