using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class InboundOrderRepository(WcsDbContext db) : IInboundOrderRepository
{
    public Task<InboundOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.InboundOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<InboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default) =>
        db.InboundOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.OrderNo == orderNo, cancellationToken);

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

    public async Task AddAsync(InboundOrder order, CancellationToken cancellationToken = default) =>
        await db.InboundOrders.AddAsync(order, cancellationToken);
}

public sealed class OutboundOrderRepository(WcsDbContext db) : IOutboundOrderRepository
{
    public Task<OutboundOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.OutboundOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<OutboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default) =>
        db.OutboundOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.OrderNo == orderNo, cancellationToken);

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

    public async Task AddAsync(OutboundOrder order, CancellationToken cancellationToken = default) =>
        await db.OutboundOrders.AddAsync(order, cancellationToken);
}
