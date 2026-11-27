using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class MoveOrderRepository(WcsDbContext db) : IMoveOrderRepository
{
    public Task<MoveOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.MoveOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<MoveOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default) =>
        db.MoveOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.OrderNo == orderNo, cancellationToken);

    public async Task<IReadOnlyList<MoveOrder>> ListByStatusAsync(
        MoveOrderStatus status,
        CancellationToken cancellationToken = default) =>
        await db.MoveOrders
            .Include(x => x.Lines)
            .Where(x => x.Status == status)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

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

    public async Task AddAsync(MoveOrder order, CancellationToken cancellationToken = default) =>
        await db.MoveOrders.AddAsync(order, cancellationToken);
}
