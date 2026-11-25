namespace WcsDemo.Domain.Wms.Repositories;

/// <summary>入库单仓储。</summary>
public interface IInboundOrderRepository
{
    Task<InboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default);

    Task AddAsync(InboundOrder order, CancellationToken cancellationToken = default);
}

/// <summary>出库单仓储。</summary>
public interface IOutboundOrderRepository
{
    Task<OutboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default);

    Task AddAsync(OutboundOrder order, CancellationToken cancellationToken = default);
}
