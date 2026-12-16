using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

/// <summary>入库单聚合仓储实现。</summary>
/// <remarks>统一预加载 <c>Lines</c> 明细并保持 EF Core 变更追踪，便于业务服务直接触发聚合状态跃迁后由工作单元统一提交。</remarks>
public sealed class InboundOrderRepository(WcsDbContext db) : IInboundOrderRepository
{
    /// <summary>按主键查询入库单及其明细行。</summary>
    public Task<InboundOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.InboundOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    /// <summary>按入库单号查询入库单及其明细行。</summary>
    public Task<InboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default) =>
        db.InboundOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.OrderNo == orderNo, cancellationToken);

    /// <summary>按可选状态筛选入库单列表（按 <c>Id</c> 倒序排列）。</summary>
    public async Task<IReadOnlyList<InboundOrder>> ListAsync(
        InboundOrderStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var query = db.InboundOrders.Include(x => x.Lines).AsQueryable();
        if (status.HasValue)
            query = query.Where(x => x.Status == status.Value);

        return await query
            .OrderByDescending(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>新增入库单聚合根。</summary>
    public async Task AddAsync(InboundOrder order, CancellationToken cancellationToken = default) =>
        await db.InboundOrders.AddAsync(order, cancellationToken);
}

/// <summary>出库单聚合仓储实现。</summary>
/// <remarks>统一预加载 <c>Lines</c> 明细并保持 EF Core 变更追踪，供出库分配、拣选确认与回写进度使用。</remarks>
public sealed class OutboundOrderRepository(WcsDbContext db) : IOutboundOrderRepository
{
    /// <summary>按主键查询出库单及其明细行。</summary>
    public Task<OutboundOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.OutboundOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    /// <summary>按出库单号查询出库单及其明细行。</summary>
    public Task<OutboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default) =>
        db.OutboundOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.OrderNo == orderNo, cancellationToken);

    /// <summary>按可选状态筛选出库单列表（按 <c>Id</c> 倒序排列）。</summary>
    public async Task<IReadOnlyList<OutboundOrder>> ListAsync(
        OutboundOrderStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var query = db.OutboundOrders.Include(x => x.Lines).AsQueryable();
        if (status.HasValue)
            query = query.Where(x => x.Status == status.Value);

        return await query
            .OrderByDescending(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>新增出库单聚合根。</summary>
    public async Task AddAsync(OutboundOrder order, CancellationToken cancellationToken = default) =>
        await db.OutboundOrders.AddAsync(order, cancellationToken);
}
