using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

/// <summary>搬运与充电任务仓储实现。</summary>
/// <remarks>所有查询保留 EF Core 变更追踪，便于调度器与执行器直接推动任务状态机并由工作单元统一持久化。</remarks>
public sealed class TransferTaskRepository(WcsDbContext db) : ITransferTaskRepository
{
    /// <summary>按主键查询任务。</summary>
    public Task<TransferTask?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.TransferTasks.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    /// <summary>按任务号查询任务。</summary>
    public Task<TransferTask?> GetByNoAsync(string taskNo, CancellationToken cancellationToken = default) =>
        db.TransferTasks.FirstOrDefaultAsync(x => x.TaskNo == taskNo, cancellationToken);

    /// <summary>查询全部处于排队状态（含等待让路）的任务，按优先级降序、主键升序排列。</summary>
    public async Task<IReadOnlyList<TransferTask>> ListQueuedAsync(
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.Status == TransferTaskStatus.Queued)
            .OrderByDescending(x => x.Priority)
            // 同优先级下按入队主键升序保证 FIFO 公平调度
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>查询当前可直接派发的排队任务（排除 <c>WaitingForClearance</c> 等待让路解锁的任务）。</summary>
    public async Task<IReadOnlyList<TransferTask>> ListDispatchableQueuedAsync(
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            // WaitingForClearance 任务需等待前方阻挡容器让位后再恢复可调度状态，但仍保留 Queued 状态
            .Where(x => x.Status == TransferTaskStatus.Queued && !x.WaitingForClearance)
            .OrderByDescending(x => x.Priority)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>按主键升序查询指定复合父任务下的全部子任务。</summary>
    public async Task<IReadOnlyList<TransferTask>> ListChildrenAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.ParentTaskId == parentTaskId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>查询关联到指定业务单号的任务列表。</summary>
    public async Task<IReadOnlyList<TransferTask>> ListByOrderNoAsync(
        string orderNo,
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.OrderNo == orderNo)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>按任务主键集合批量查询任务，避免逐条回查产生 N+1 数据库往返。</summary>
    public async Task<IReadOnlyList<TransferTask>> ListByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default)
    {
        // 去重并短路空集合，防止发出空的 IN 谓词
        var idSet = ids.ToHashSet();
        if (idSet.Count == 0)
            return [];

        return await db.TransferTasks
            .Where(x => idSet.Contains(x.Id))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>按业务单号集合批量查询关联任务，用于单据列表页一次性聚合任务进度（防 N+1）。</summary>
    public async Task<IReadOnlyList<TransferTask>> ListByOrderNosAsync(
        IEnumerable<string> orderNos,
        CancellationToken cancellationToken = default)
    {
        // 过滤空白单号并按精确序数去重；空集合直接短路返回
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

    /// <summary>按可选状态与类型分页截断查询任务列表（按 <c>Id</c> 倒序）。</summary>
    /// <param name="status">可选任务状态筛选。</param>
    /// <param name="type">可选任务类型筛选。</param>
    /// <param name="take">返回条数上限，必须大于 0，默认 200。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>满足条件的任务列表。</returns>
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

    /// <summary>查询全部处于 <see cref="TransferTaskStatus.WaitingPickup"/> 等待人工/自动取货确认的任务。</summary>
    public async Task<IReadOnlyList<TransferTask>> ListWaitingPickupAsync(
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.Status == TransferTaskStatus.WaitingPickup)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>检查是否存在尚未终结（排队、执行中或待取货）的活动任务，用作布局切换/重置前置守卫。</summary>
    public Task<bool> AnyActiveAsync(CancellationToken cancellationToken = default) =>
        db.TransferTasks.AnyAsync(
            x => x.Status == TransferTaskStatus.Queued
                || x.Status == TransferTaskStatus.Executing
                || x.Status == TransferTaskStatus.WaitingPickup,
            cancellationToken);

    /// <summary>新增任务实体。</summary>
    public async Task AddAsync(TransferTask task, CancellationToken cancellationToken = default) =>
        await db.TransferTasks.AddAsync(task, cancellationToken);
}

/// <summary>任务分段步骤仓储实现。</summary>
public sealed class TaskStepRepository(WcsDbContext db) : ITaskStepRepository
{
    /// <summary>按主键查询任务步骤。</summary>
    public Task<TaskStep?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.TaskSteps.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    /// <summary>按分段序号升序查询指定任务的全部执行步骤。</summary>
    public async Task<IReadOnlyList<TaskStep>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default) =>
        await db.TaskSteps
            .Where(x => x.TransferTaskId == transferTaskId)
            .OrderBy(x => x.SegmentIndex)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>新增任务分段步骤。</summary>
    public async Task AddAsync(TaskStep step, CancellationToken cancellationToken = default) =>
        await db.TaskSteps.AddAsync(step, cancellationToken);
}

/// <summary>任务生命周期事件仓储实现。</summary>
public sealed class TaskEventRepository(WcsDbContext db) : ITaskEventRepository
{
    /// <summary>按发生时间升序查询指定任务的生命周期事件时间线。</summary>
    public async Task<IReadOnlyList<TaskEvent>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default) =>
        await db.TaskEvents
            .Where(x => x.TransferTaskId == transferTaskId)
            .OrderBy(x => x.OccurredAt)
            // Id 作为同微秒时间戳下的稳定次级排序键
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    /// <summary>追加一条任务生命周期事件。</summary>
    public async Task AddAsync(TaskEvent taskEvent, CancellationToken cancellationToken = default) =>
        await db.TaskEvents.AddAsync(taskEvent, cancellationToken);
}
