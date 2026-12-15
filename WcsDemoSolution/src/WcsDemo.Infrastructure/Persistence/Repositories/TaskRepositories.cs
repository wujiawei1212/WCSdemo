using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class TransferTaskRepository(WcsDbContext db) : ITransferTaskRepository
{
    public Task<TransferTask?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.TransferTasks.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<TransferTask?> GetByNoAsync(string taskNo, CancellationToken cancellationToken = default) =>
        db.TransferTasks.FirstOrDefaultAsync(x => x.TaskNo == taskNo, cancellationToken);

    public async Task<IReadOnlyList<TransferTask>> ListQueuedAsync(
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.Status == TransferTaskStatus.Queued)
            .OrderByDescending(x => x.Priority)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TransferTask>> ListDispatchableQueuedAsync(
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.Status == TransferTaskStatus.Queued && !x.WaitingForClearance)
            .OrderByDescending(x => x.Priority)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TransferTask>> ListChildrenAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.ParentTaskId == parentTaskId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TransferTask>> ListByOrderNoAsync(
        string orderNo,
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.OrderNo == orderNo)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TransferTask>> ListByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default)
    {
        var idSet = ids.ToHashSet();
        if (idSet.Count == 0)
            return [];

        return await db.TransferTasks
            .Where(x => idSet.Contains(x.Id))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TransferTask>> ListByOrderNosAsync(
        IEnumerable<string> orderNos,
        CancellationToken cancellationToken = default)
    {
        var orderNoSet = orderNos
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);
        if (orderNoSet.Count == 0)
            return [];

        return await db.TransferTasks
            .Where(x => x.OrderNo != null && orderNoSet.Contains(x.OrderNo))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TransferTask>> ListAllAsync(
        TransferTaskStatus? status = null,
        TransferTaskType? type = null,
        int take = 200,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(take, 0);

        var query = db.TransferTasks.AsQueryable();
        if (status.HasValue)
            query = query.Where(x => x.Status == status.Value);
        if (type.HasValue)
            query = query.Where(x => x.Type == type.Value);

        return await query
            .OrderByDescending(x => x.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TransferTask>> ListWaitingPickupAsync(
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.Status == TransferTaskStatus.WaitingPickup)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public Task<bool> AnyActiveAsync(CancellationToken cancellationToken = default) =>
        db.TransferTasks.AnyAsync(
            x => x.Status == TransferTaskStatus.Queued
                || x.Status == TransferTaskStatus.Executing
                || x.Status == TransferTaskStatus.WaitingPickup,
            cancellationToken);

    public async Task AddAsync(TransferTask task, CancellationToken cancellationToken = default) =>
        await db.TransferTasks.AddAsync(task, cancellationToken);
}

public sealed class TaskStepRepository(WcsDbContext db) : ITaskStepRepository
{
    public Task<TaskStep?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.TaskSteps.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public async Task<IReadOnlyList<TaskStep>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default) =>
        await db.TaskSteps
            .Where(x => x.TransferTaskId == transferTaskId)
            .OrderBy(x => x.SegmentIndex)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(TaskStep step, CancellationToken cancellationToken = default) =>
        await db.TaskSteps.AddAsync(step, cancellationToken);
}

public sealed class TaskEventRepository(WcsDbContext db) : ITaskEventRepository
{
    public async Task<IReadOnlyList<TaskEvent>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default) =>
        await db.TaskEvents
            .Where(x => x.TransferTaskId == transferTaskId)
            .OrderBy(x => x.OccurredAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(TaskEvent taskEvent, CancellationToken cancellationToken = default) =>
        await db.TaskEvents.AddAsync(taskEvent, cancellationToken);
}
