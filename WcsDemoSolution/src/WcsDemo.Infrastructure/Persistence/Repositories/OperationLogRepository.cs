using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

/// <summary>系统操作审计日志仓储实现。</summary>
public sealed class OperationLogRepository(WcsDbContext db) : IOperationLogRepository
{
    /// <summary>追加一条操作审计日志。</summary>
    public async Task AddAsync(OperationLog log, CancellationToken cancellationToken = default) =>
        await db.OperationLogs.AddAsync(log, cancellationToken);

    /// <summary>按发生时间倒序查询最近的操作审计日志。</summary>
    /// <param name="take">返回条数上限，必须大于 0。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按时间及主键倒序排列的日志列表。</returns>
    public async Task<IReadOnlyList<OperationLog>> ListRecentAsync(
        int take,
        CancellationToken cancellationToken = default)
    {
        if (take <= 0)
            throw new ArgumentOutOfRangeException(nameof(take), "查询条数必须大于 0");

        return await db.OperationLogs
            .OrderByDescending(x => x.OccurredAt)
            // Id 作为同微秒时间戳下的稳定次级排序键
            .ThenByDescending(x => x.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }
}
