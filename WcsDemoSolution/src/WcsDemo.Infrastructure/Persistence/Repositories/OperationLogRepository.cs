using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class OperationLogRepository(WcsDbContext db) : IOperationLogRepository
{
    public async Task AddAsync(OperationLog log, CancellationToken cancellationToken = default) =>
        await db.OperationLogs.AddAsync(log, cancellationToken);

    public async Task<IReadOnlyList<OperationLog>> ListRecentAsync(
        int take,
        CancellationToken cancellationToken = default)
    {
        if (take <= 0)
            throw new ArgumentOutOfRangeException(nameof(take), "查询条数必须大于 0");

        return await db.OperationLogs
            .OrderByDescending(x => x.OccurredAt)
            .ThenByDescending(x => x.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }
}
