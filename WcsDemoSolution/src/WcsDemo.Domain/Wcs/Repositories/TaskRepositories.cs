namespace WcsDemo.Domain.Wcs.Repositories;

/// <summary>WCS 任务仓储。</summary>
public interface ITransferTaskRepository
{
    Task<TransferTask?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<TransferTask?> GetByNoAsync(string taskNo, CancellationToken cancellationToken = default);

    /// <summary>排队任务：优先级降序，同优先级按创建顺序（Id 升序）。</summary>
    Task<IReadOnlyList<TransferTask>> ListQueuedAsync(CancellationToken cancellationToken = default);

    /// <summary>可立即调度的排队任务（排除等待清障中的父任务）：优先级降序，Id 升序。</summary>
    Task<IReadOnlyList<TransferTask>> ListDispatchableQueuedAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TransferTask>> ListChildrenAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TransferTask>> ListByOrderNoAsync(
        string orderNo,
        CancellationToken cancellationToken = default);

    /// <summary>按主键批量查询搬运任务（用于关联父任务号解析）。</summary>
    Task<IReadOnlyList<TransferTask>> ListByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default);

    /// <summary>按关联业务单号批量查询搬运任务（用于历史移库单/流水编码回溯）。</summary>
    Task<IReadOnlyList<TransferTask>> ListByOrderNosAsync(
        IEnumerable<string> orderNos,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TransferTask>> ListAllAsync(
        TransferTaskStatus? status = null,
        TransferTaskType? type = null,
        int take = 200,
        CancellationToken cancellationToken = default);

    /// <summary>等待人工确认取货的出库任务：按创建顺序（Id 升序）。</summary>
    Task<IReadOnlyList<TransferTask>> ListWaitingPickupAsync(CancellationToken cancellationToken = default);

    /// <summary>是否存在排队中、执行中或等待取货的搬运任务。</summary>
    Task<bool> AnyActiveAsync(CancellationToken cancellationToken = default);

    Task AddAsync(TransferTask task, CancellationToken cancellationToken = default);
}

/// <summary>任务步骤仓储。</summary>
public interface ITaskStepRepository
{
    Task<TaskStep?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TaskStep>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default);

    Task AddAsync(TaskStep step, CancellationToken cancellationToken = default);
}

/// <summary>任务事件仓储。</summary>
public interface ITaskEventRepository
{
    Task<IReadOnlyList<TaskEvent>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default);

    Task AddAsync(TaskEvent taskEvent, CancellationToken cancellationToken = default);
}
