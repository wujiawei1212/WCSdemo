namespace WcsDemo.Domain.Wms.Repositories;

/// <summary>移库单仓储。</summary>
public interface IMoveOrderRepository
{
    /// <summary>按主键查询移库单（含明细）。</summary>
    Task<MoveOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按移库单号查询移库单（含明细）。</summary>
    Task<MoveOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default);

    /// <summary>按状态筛选查询移库单列表。</summary>
    Task<IReadOnlyList<MoveOrder>> ListByStatusAsync(
        MoveOrderStatus status,
        CancellationToken cancellationToken = default);

    /// <summary>列出全部移库单，可按状态过滤。</summary>
    Task<IReadOnlyList<MoveOrder>> ListAllAsync(
        MoveOrderStatus? status = null,
        CancellationToken cancellationToken = default);

    /// <summary>新增移库单。</summary>
    Task AddAsync(MoveOrder order, CancellationToken cancellationToken = default);
}
