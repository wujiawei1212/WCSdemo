using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

/// <summary>移库单聚合仓储实现。</summary>
/// <remarks>统一预加载 <c>Lines</c> 明细并保持 EF Core 变更追踪，确保移库单状态流转与明细更新可在同一工作单元内提交。</remarks>
public sealed class MoveOrderRepository(WcsDbContext db) : IMoveOrderRepository
{
    /// <summary>按主键查询移库单及其全部明细行。</summary>
    public Task<MoveOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.MoveOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    /// <summary>按移库单号查询移库单及其全部明细行。</summary>
    public Task<MoveOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default) =>
        db.MoveOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.OrderNo == orderNo, cancellationToken);

    /// <summary>按状态查询移库单（按 <c>Id</c> 升序保证调度/审批先后顺序）。</summary>
    public async Task<IReadOnlyList<MoveOrder>> ListByStatusAsync(
        MoveOrderStatus status,
        CancellationToken cancellationToken = default) =>
        await db.MoveOrders
            .Include(x => x.Lines)
            .Where(x => x.Status == status)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>查询移库单列表（按 <c>Id</c> 倒序用于前端最新单据优先展示，可按状态过滤）。</summary>
    public async Task<IReadOnlyList<MoveOrder>> ListAllAsync(
        MoveOrderStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var query = db.MoveOrders.Include(x => x.Lines).AsQueryable();
        if (status.HasValue)
            query = query.Where(x => x.Status == status.Value);

        return await query
            .OrderByDescending(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>新增移库单聚合根（随同明细行一并加入上下文追踪）。</summary>
    public async Task AddAsync(MoveOrder order, CancellationToken cancellationToken = default) =>
        await db.MoveOrders.AddAsync(order, cancellationToken);
}
