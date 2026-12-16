using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Wms.Services;

/// <summary>单据与任务编号生成器（严格限制在 32 字符以内，避免高并发/测试循环碰撞）。</summary>
internal static class OrderNoGenerator
{
    /// <summary>生成格式为 <c>{PREFIX}-{yyyyMMddHHmmss}-{8位GUID}</c> 的唯一单据或任务编号。</summary>
    public static string Next(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            throw new ArgumentException("单号前缀不能为空", nameof(prefix));

        var normalized = prefix.Trim().ToUpperInvariant();
        var timestamp = BeijingTime.Now.ToString("yyyyMMddHHmmss");
        var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var result = $"{normalized}-{timestamp}-{suffix}";
        return result.Length <= 32 ? result : result[..32];
    }
}

/// <summary>移库、清障编排与 LIFO 恢复服务。</summary>
public interface IRelocationService
{
    /// <summary>在事务内校验移库可达性、锁定源/目标库位、创建移库单与主任务并生成前置清障任务。</summary>
    Task<MoveOrder> CreateAndStartAsync(
        long containerId,
        long targetLocationId,
        string? operatorName,
        CancellationToken ct = default);

    /// <summary>按移库单号查询移库单详情。</summary>
    Task<MoveOrder?> GetByNoAsync(string orderNo, CancellationToken ct = default);

    /// <summary>按状态筛选查询移库单列表。</summary>
    Task<IReadOnlyList<MoveOrder>> ListAsync(MoveOrderStatus? status = null, CancellationToken ct = default);

    /// <summary>按规划顺序（由外到里）逐条生成清障子任务，并标记父任务等待清障完成后再派单。</summary>
    Task ScheduleClearanceAsync(
        TransferTask parentTask,
        IReadOnlyList<ClearanceStepPlan> clearanceSteps,
        string? operatorName,
        CancellationToken ct = default);

    /// <summary>在父任务完成后，按 LIFO（由里到外）顺序检查并下发暂存容器的恢复任务。</summary>
    Task TryTriggerRestoreAsync(TransferTask parentTask, CancellationToken ct = default);
}

/// <summary>移库、清障编排与 LIFO 恢复服务实现。</summary>
public sealed class RelocationService(
    IMoveOrderRepository moveOrders,
    IContainerRepository containers,
    ILocationRepository locations,
    ILayoutRepository layouts,
    ITransferTaskRepository tasks,
    ITaskEventRepository taskEvents,
    IOperationLogRepository operationLogs,
    IReachabilityService reachability,
    IUnitOfWork unitOfWork,
    IWcsMonitorNotifier? monitorNotifier = null) : IRelocationService
{
    private const int DefaultMovePriority = 50;
    // 清障任务优先级在父任务基础上提高 30，确保高于普通出入库/移库主任务
    private const int ClearancePriorityOffset = 30;
    private const int RestorePriority = 70;
    private readonly IWcsMonitorNotifier _monitorNotifier = monitorNotifier ?? NullWcsMonitorNotifier.Instance;

    public async Task<MoveOrder> CreateAndStartAsync(
        long containerId,
        long targetLocationId,
        string? operatorName,
        CancellationToken ct = default)
    {
        MoveOrder? createdOrder = null;
        await unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            var container = await containers.GetByIdAsync(containerId, innerCt)
                ?? throw new KeyNotFoundException($"容器 {containerId} 不存在");

            if (container.Status != ContainerStatus.InStock || !container.LocationId.HasValue)
                throw new DomainException($"容器 {container.Barcode} 当前状态 {container.Status} 不在库，无法发起移库");

            var sourceLoc = await locations.GetByIdAsync(container.LocationId.Value, innerCt)
                ?? throw new KeyNotFoundException($"源库位 {container.LocationId.Value} 不存在");
            var targetLoc = await locations.GetByIdAsync(targetLocationId, innerCt)
                ?? throw new KeyNotFoundException($"目标库位 {targetLocationId} 不存在");

            if (sourceLoc.Status != LocationStatus.Occupied)
                throw new DomainException($"源库位 {sourceLoc.Code} 当前状态 {sourceLoc.Status} 不能发起移库");
            if (targetLoc.Status != LocationStatus.Free)
                throw new DomainException($"目标库位 {targetLoc.Code} 当前状态 {targetLoc.Status} 不可用");

            // 先进行可达性与清障规划，不可达时直接抛异常且不修改任何实体状态
            var plan = await reachability.PlanForMoveAsync(sourceLoc, targetLoc, innerCt);

            sourceLoc.Reserve();
            targetLoc.Lock();

            var moveOrder = new MoveOrder(OrderNoGenerator.Next("MOV"));
            moveOrder.AddLine(container.Id, sourceLoc.Id, targetLoc.Id);
            moveOrder.Start();
            await moveOrders.AddAsync(moveOrder, innerCt);

            var parentTask = new TransferTask(
                OrderNoGenerator.Next("TSK"),
                TransferTaskType.Move,
                DefaultMovePriority,
                sourceLoc.Code,
                targetLoc.Code,
                moveOrder.OrderNo);
            if (plan.ClearanceSteps.Count > 0)
                parentTask.MarkWaitingForClearance();

            await tasks.AddAsync(parentTask, innerCt);

            await operationLogs.AddAsync(
                new OperationLog("MoveOrder", $"创建并启动移库单 {moveOrder.OrderNo}：{sourceLoc.Code} → {targetLoc.Code}", operatorName),
                innerCt);

            // 先保存主任务以获得自增 Id，供清障子任务与事件关联
            await unitOfWork.SaveChangesAsync(innerCt);

            if (plan.ClearanceSteps.Count > 0)
            {
                await ScheduleClearanceAsync(parentTask, plan.ClearanceSteps, operatorName, innerCt);
                await unitOfWork.SaveChangesAsync(innerCt);
            }

            createdOrder = moveOrder;
        }, ct);

        return createdOrder!;
    }

    public Task<MoveOrder?> GetByNoAsync(string orderNo, CancellationToken ct = default) =>
        moveOrders.GetByNoAsync(orderNo, ct);

    public Task<IReadOnlyList<MoveOrder>> ListAsync(MoveOrderStatus? status = null, CancellationToken ct = default) =>
        moveOrders.ListAllAsync(status, ct);

    public async Task ScheduleClearanceAsync(
        TransferTask parentTask,
        IReadOnlyList<ClearanceStepPlan> clearanceSteps,
        string? operatorName,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(parentTask);
        ArgumentNullException.ThrowIfNull(clearanceSteps);

        if (clearanceSteps.Count == 0)
            return;

        var buffersById = await LoadCurrentBuffersByIdAsync(ct);
        var createdTasks = new List<TransferTask>(clearanceSteps.Count);

        foreach (var step in clearanceSteps)
        {
            var sourceLoc = await locations.GetByIdAsync(step.SourceLocationId, ct)
                ?? throw new KeyNotFoundException($"清障源库位 {step.SourceLocationId} 不存在");

            if (!buffersById.TryGetValue(step.TargetBufferId, out var buffer))
                throw new KeyNotFoundException($"清障目标缓冲位 {step.TargetBufferId} 不存在");

            if (sourceLoc.Status == LocationStatus.Occupied)
                sourceLoc.Reserve();

            var clrOrder = new MoveOrder(OrderNoGenerator.Next("CLR"), parentTask.Id);
            clrOrder.AddClearanceLine(step.ContainerId, step.SourceLocationId, step.TargetBufferId);
            clrOrder.Start();
            await moveOrders.AddAsync(clrOrder, ct);

            var clrTask = new TransferTask(
                OrderNoGenerator.Next("TSK"),
                TransferTaskType.Clearance,
                parentTask.Priority + ClearancePriorityOffset,
                sourceLoc.Code,
                buffer.Code,
                clrOrder.OrderNo,
                parentTask.Id);
            await tasks.AddAsync(clrTask, ct);
            createdTasks.Add(clrTask);
            // 逐条落库确保清障子任务自增 Id 严格按由外到里顺序递增，供 WCS 引擎串行派单门禁依据
            await unitOfWork.SaveChangesAsync(ct);
        }

        if (!parentTask.WaitingForClearance)
            parentTask.MarkWaitingForClearance();

        await taskEvents.AddAsync(
            new TaskEvent(parentTask.Id, TaskEventType.Clearance, $"生成 {clearanceSteps.Count} 个清障任务"),
            ct);
        await operationLogs.AddAsync(
            new OperationLog("Clearance", $"父任务 {parentTask.TaskNo} 生成 {clearanceSteps.Count} 个清障任务", operatorName),
            ct);

        await NotifyRelocationTasksAsync(parentTask, createdTasks, TransferTaskType.Clearance, ct);
    }

    public async Task TryTriggerRestoreAsync(TransferTask parentTask, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(parentTask);

        var stagedList = await containers.ListStagedByParentTaskAsync(parentTask.Id, ct);
        if (stagedList.Count == 0)
            return;

        // 真实 LIFO：按已完成清障任务的完成时间降序（同时间按 Task.Id 降序）排序，无清障记录时回退至 Container.Id 降序
        var lifoRanks = await BuildClearanceLifoRanksAsync(parentTask.Id, ct);
        var stagedContainers = stagedList
            .OrderBy(c => lifoRanks.TryGetValue(c.Id, out var rank) ? rank : int.MaxValue)
            .ThenByDescending(c => c.Id)
            .ToList();

        var buffersById = await LoadCurrentBuffersByIdAsync(ct);
        var vacatingContainerIds = new HashSet<long>();
        var createdRestoreTasks = new List<TransferTask>(stagedContainers.Count);

        foreach (var container in stagedContainers)
        {
            if (!container.StagingBufferId.HasValue || !container.OriginalLocationId.HasValue)
                throw new DomainException($"暂存容器 {container.Barcode} 缺少缓冲位或原库位记录");

            var bufferId = container.StagingBufferId.Value;
            var origLocId = container.OriginalLocationId.Value;

            buffersById.TryGetValue(bufferId, out var buffer);
            var origLoc = await locations.GetByIdAsync(origLocId, ct);

            var bufferCode = buffer?.Code ?? $"BUF-{bufferId}";
            var origLocCode = origLoc?.Code ?? $"LOC-{origLocId}";

            var canRestore = buffer is not null
                && origLoc is not null
                && origLoc.Status == LocationStatus.Free
                && await reachability.CanRestoreFromBufferAsync(
                    buffer.Id,
                    origLoc,
                    extraBlockedLocationIds: null,
                    vacatingContainerIds: vacatingContainerIds,
                    ct: ct);

            if (!canRestore)
            {
                var failedOrder = new MoveOrder(OrderNoGenerator.Next("RST"), parentTask.Id);
                failedOrder.AddRestoreLine(container.Id, bufferId, origLocId);
                failedOrder.Start();
                failedOrder.Fail();
                await moveOrders.AddAsync(failedOrder, ct);

                var failedTask = new TransferTask(
                    OrderNoGenerator.Next("TSK"),
                    TransferTaskType.Restore,
                    RestorePriority,
                    bufferCode,
                    origLocCode,
                    failedOrder.OrderNo,
                    parentTask.Id);
                failedTask.Fail("RESTORE_BLOCKED");
                await tasks.AddAsync(failedTask, ct);

                var reason = ResolveRestoreBlockedReason(buffer, bufferCode, origLoc, origLocId);
                await taskEvents.AddAsync(
                    new TaskEvent(parentTask.Id, TaskEventType.Fault, $"恢复任务 {failedTask.TaskNo} 受阻（RESTORE_BLOCKED）：{reason}"),
                    ct);
                await operationLogs.AddAsync(
                    new OperationLog("RestoreBlocked", $"父任务 {parentTask.TaskNo} 恢复容器 {container.Barcode} 受阻：{reason}"),
                    ct);
                // 逐条落库确保受阻恢复任务也严格按 LIFO 顺序获得自增 Id
                await unitOfWork.SaveChangesAsync(ct);
                continue;
            }

            origLoc!.Lock();
            vacatingContainerIds.Add(container.Id);

            var rstOrder = new MoveOrder(OrderNoGenerator.Next("RST"), parentTask.Id);
            rstOrder.AddRestoreLine(container.Id, buffer!.Id, origLoc.Id);
            rstOrder.Start();
            await moveOrders.AddAsync(rstOrder, ct);

            var restoreTask = new TransferTask(
                OrderNoGenerator.Next("TSK"),
                TransferTaskType.Restore,
                RestorePriority,
                buffer.Code,
                origLoc.Code,
                rstOrder.OrderNo,
                parentTask.Id);
            await tasks.AddAsync(restoreTask, ct);
            createdRestoreTasks.Add(restoreTask);

            await taskEvents.AddAsync(
                new TaskEvent(parentTask.Id, TaskEventType.Restore, $"生成恢复任务 {restoreTask.TaskNo}：{buffer.Code} → {origLoc.Code}"),
                ct);
            // 逐条落库确保恢复子任务自增 Id 严格按 LIFO（由里到外）顺序递增，供 WCS 引擎串行派单门禁依据
            await unitOfWork.SaveChangesAsync(ct);
        }

        // 仅在全部恢复任务或故障记录保存后再广播监控通知，避免前端收到未提交的任务 ID
        await NotifyRelocationTasksAsync(parentTask, createdRestoreTasks, TransferTaskType.Restore, ct);
    }

    private async Task NotifyRelocationTasksAsync(
        TransferTask parentTask,
        IReadOnlyCollection<TransferTask> childTasks,
        TransferTaskType taskType,
        CancellationToken ct)
    {
        if (childTasks.Count == 0)
            return;

        await unitOfWork.SaveChangesAsync(ct);
        foreach (var childTask in childTasks)
        {
            await _monitorNotifier.NotifyRelocationCreatedAsync(
                new RelocationCreatedEvent(
                    parentTask.Id,
                    childTask.Id,
                    childTask.TaskNo,
                    taskType,
                    childTask.SourceCode,
                    childTask.TargetCode,
                    BeijingTime.Now,
                    parentTask.TaskNo),
                ct);
        }
    }

    private async Task<Dictionary<long, int>> BuildClearanceLifoRanksAsync(long parentTaskId, CancellationToken ct)
    {
        // 最后完成清障的容器位于巷道最里侧，恢复时必须最先归位（rank=0），依次由里到外恢复才不会互相挡道
        var childTasks = await tasks.ListChildrenAsync(parentTaskId, ct);
        var completedClearances = childTasks
            .Where(t => t.Type == TransferTaskType.Clearance
                && t.Status == TransferTaskStatus.Completed
                && !string.IsNullOrWhiteSpace(t.OrderNo))
            .OrderByDescending(t => t.FinishedAt ?? t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .ToList();

        var ranks = new Dictionary<long, int>(completedClearances.Count);
        var nextRank = 0;
        foreach (var ctask in completedClearances)
        {
            var moveOrder = await moveOrders.GetByNoAsync(ctask.OrderNo!, ct);
            if (moveOrder is null)
                continue;

            foreach (var line in moveOrder.Lines)
            {
                if (ranks.TryAdd(line.ContainerId, nextRank))
                    nextRank++;
            }
        }

        return ranks;
    }

    private async Task<Dictionary<long, BufferPosition>> LoadCurrentBuffersByIdAsync(CancellationToken ct)
    {
        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        var version = warehouse is null ? null : await layouts.GetCurrentVersionAsync(warehouse.Id, ct);
        if (warehouse is null || version is null)
            throw new DomainException("仓库尚未发布有效布局");

        var buffers = await layouts.ListBufferPositionsAsync(version.Id, ct);
        return buffers.ToDictionary(b => b.Id);
    }

    private static string ResolveRestoreBlockedReason(
        BufferPosition? buffer,
        string bufferCode,
        Location? origLoc,
        long origLocId)
    {
        if (buffer is null)
            return $"缓冲位 {bufferCode} 在当前生效布局中不存在";
        if (origLoc is null)
            return $"原库位 {origLocId} 不存在";
        if (origLoc.Status != LocationStatus.Free)
            return $"原库位 {origLoc.Code} 当前状态为 {origLoc.Status}";
        return $"从缓冲位 {bufferCode} 返回原库位 {origLoc.Code} 通路受阻";
    }
}
