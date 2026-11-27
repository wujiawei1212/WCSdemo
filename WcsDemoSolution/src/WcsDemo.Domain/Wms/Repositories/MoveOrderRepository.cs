namespace WcsDemo.Domain.Wms.Repositories;

/// <summary>移库单仓储。</summary>
public interface IMoveOrderRepository
{
    Task<MoveOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<MoveOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MoveOrder>> ListByStatusAsync(
        MoveOrderStatus status,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MoveOrder>> ListAllAsync(
        MoveOrderStatus? status = null,
        CancellationToken cancellationToken = default);

    Task AddAsync(MoveOrder order, CancellationToken cancellationToken = default);
}
