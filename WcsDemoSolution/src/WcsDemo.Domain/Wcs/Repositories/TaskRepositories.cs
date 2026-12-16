namespace WcsDemo.Domain.Wcs.Repositories;

/// <summary>WCS 任务仓储。</summary>
public interface ITransferTaskRepository
{
    /// <summary>按主键查询任务。</summary>
    Task<TransferTask?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按任务号查询任务。</summary>
    Task<TransferTask?> GetByNoAsync(string taskNo, CancellationToken cancellationToken = default);

    /// <summary>排队任务：优先级降序，同优先级按创建顺序（Id 升序）。</summary>
    Task<IReadOnlyList<TransferTask>> ListQueuedAsync(CancellationToken cancellationToken = default);

    /// <summary>可立即调度的排队任务（排除等待清障中的父任务）：优先级降序，Id 升序。</summary>
    Task<IReadOnlyList<TransferTask>> ListDispatchableQueuedAsync(CancellationToken cancellationToken = default);

    /// <summary>查询指定父任务关联的全部清障/恢复子任务。</summary>
    Task<IReadOnlyList<TransferTask>> ListChildrenAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default);

    /// <summary>按关联业务单号查询任务列表。</summary>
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

    /// <summary>按可选状态与类型筛选查询任务列表（受最大返回条数限制）。</summary>
    Task<IReadOnlyList<TransferTask>> ListAllAsync(
        TransferTaskStatus? status = null,
        TransferTaskType? type = null,
        int take = 200,
        CancellationToken cancellationToken = default);

    /// <summary>等待人工确认取货的出库任务：按创建顺序（Id 升序）。</summary>
    Task<IReadOnlyList<TransferTask>> ListWaitingPickupAsync(CancellationToken cancellationToken = default);

    /// <summary>是否存在排队中、执行中或等待取货的搬运任务。</summary>
    Task<bool> AnyActiveAsync(CancellationToken cancellationToken = default);

    /// <summary>新增 WCS 任务。</summary>
    Task AddAsync(TransferTask task, CancellationToken cancellationToken = default);
}

/// <summary>任务步骤仓储。</summary>
public interface ITaskStepRepository
{
    /// <summary>按主键查询任务步骤。</summary>
    Task<TaskStep?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按任务编号查询所属步骤列表（按分段顺序）。</summary>
    Task<IReadOnlyList<TaskStep>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default);

    /// <summary>新增任务步骤。</summary>
    Task AddAsync(TaskStep step, CancellationToken cancellationToken = default);
}

/// <summary>任务事件仓储。</summary>
public interface ITaskEventRepository
{
    /// <summary>按任务编号查询时间线审计事件。</summary>
    Task<IReadOnlyList<TaskEvent>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default);

    /// <summary>新增任务时间线事件。</summary>
    Task AddAsync(TaskEvent taskEvent, CancellationToken cancellationToken = default);
}
