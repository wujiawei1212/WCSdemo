using WcsDemo.Domain.Common;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Wms.Services;

/// <summary>WCS 任务完成与失败回调处理器，负责 WMS 库存/单据状态落账与清障恢复编排。</summary>
public sealed class WmsTaskCompletionCallback(
    ITransferTaskRepository tasks,
    IInboundOrderRepository inboundOrders,
    IOutboundOrderRepository outboundOrders,
    IMoveOrderRepository moveOrders,
    IContainerRepository containers,
    ILocationRepository locations,
    IInventoryTransactionRepository transactions,
    ITaskEventRepository taskEvents,
    IOperationLogRepository operationLogs,
    IRelocationService relocation,
    IUnitOfWork unitOfWork) : ITaskCompletionCallback
{
    /// <summary>在事务内处理搬运任务完成回调：更新任务状态、库存/库位/单据落账，并在主任务完成后触发清障容器 LIFO 恢复。</summary>
    public async Task OnTaskCompletedAsync(long transferTaskId, CancellationToken cancellationToken = default)
    {
        var task = await tasks.GetByIdAsync(transferTaskId, cancellationToken)
            ?? throw new KeyNotFoundException($"搬运任务 {transferTaskId} 不存在");

        // 充电、离桩、让路等设备控制类任务不涉及 WMS 库存或库位状态变更，直接跳过
        if (task.Type is TransferTaskType.Charge
            or TransferTaskType.IdleCharge
            or TransferTaskType.LeaveCharger
            or TransferTaskType.LeaveConveyor
            or TransferTaskType.Yield)
            return;

        await unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            EnsureTaskCompleted(task);

            switch (task.Type)
            {
                case TransferTaskType.Inbound:
                    await HandleInboundCompletedAsync(task, innerCt);
                    await relocation.TryTriggerRestoreAsync(task, innerCt);
                    break;

                case TransferTaskType.Outbound:
                    await HandleOutboundCompletedAsync(task, innerCt);
                    await relocation.TryTriggerRestoreAsync(task, innerCt);
                    break;

                case TransferTaskType.Move:
                    await HandleMoveCompletedAsync(task, innerCt);
                    await relocation.TryTriggerRestoreAsync(task, innerCt);
                    break;

                case TransferTaskType.Clearance:
                    await HandleClearanceCompletedAsync(task, innerCt);
                    break;

                case TransferTaskType.Restore:
                    await HandleRestoreCompletedAsync(task, innerCt);
                    break;
            }

            await unitOfWork.SaveChangesAsync(innerCt);
        }, cancellationToken);
    }

    /// <summary>处理搬运任务失败回调：记录故障事件与日志、同步将关联移库/清障/恢复单置为失败，并保留现场不回滚已完成清障。</summary>
    public async Task OnTaskFailedAsync(
        long transferTaskId,
        string errorCode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(errorCode))
            throw new DomainException("失败必须记录故障码");

        var task = await tasks.GetByIdAsync(transferTaskId, cancellationToken)
            ?? throw new KeyNotFoundException($"搬运任务 {transferTaskId} 不存在");

        if (task.Status is TransferTaskStatus.Queued or TransferTaskStatus.Executing)
        {
            task.Fail(errorCode);
        }
        else if (task.Status != TransferTaskStatus.Failed)
        {
            throw new DomainException($"任务 {task.TaskNo} 当前状态 {task.Status} 不能执行失败回调");
        }

        await taskEvents.AddAsync(
            new TaskEvent(task.Id, TaskEventType.Fault, errorCode),
            cancellationToken);
        await operationLogs.AddAsync(
            new OperationLog("TaskFault", $"任务 {task.TaskNo}（{task.Type}）执行失败：{errorCode}"),
            cancellationToken);

        if (task.Type is TransferTaskType.Move or TransferTaskType.Clearance or TransferTaskType.Restore
            && !string.IsNullOrWhiteSpace(task.OrderNo))
        {
            var moveOrder = await moveOrders.GetByNoAsync(task.OrderNo, cancellationToken);
            if (moveOrder is not null
                && moveOrder.Status is MoveOrderStatus.Created or MoveOrderStatus.Executing)
            {
                moveOrder.Fail();
            }
        }

        // 不回滚任何已完成的清障移库，保留现场等待人工介入
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private static void EnsureTaskCompleted(TransferTask task)
    {
        // 兼容直跳完成（单元测试或快捷仿真）、执行中完成、以及出库待取货（WaitingPickup）人工/自动确认取货三种收敛路径
        if (task.Status == TransferTaskStatus.Queued)
        {
            task.Start();
            task.Complete();
        }
        else if (task.Status == TransferTaskStatus.Executing)
        {
            task.Complete();
        }
        else if (task.Status == TransferTaskStatus.WaitingPickup)
        {
            task.ConfirmPickup();
        }
        else if (task.Status != TransferTaskStatus.Completed)
        {
            throw new DomainException($"任务 {task.TaskNo} 当前状态 {task.Status} 不能执行完成回调");
        }
    }

    private async Task HandleInboundCompletedAsync(TransferTask task, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(task.OrderNo))
            throw new DomainException($"入库任务 {task.TaskNo} 缺少关联单号");

        var order = await inboundOrders.GetByNoAsync(task.OrderNo, ct)
            ?? throw new KeyNotFoundException($"入库单 {task.OrderNo} 不存在");
        var targetLoc = await locations.GetByCodeAsync(task.TargetCode, ct)
            ?? throw new KeyNotFoundException($"入库目标库位 {task.TargetCode} 不存在");

        var line = order.Lines.FirstOrDefault(l => l.TargetLocationId == targetLoc.Id)
            ?? throw new DomainException($"入库单 {order.OrderNo} 未找到目标库位 {targetLoc.Code} 对应的明细");

        if (targetLoc.Status != LocationStatus.Locked)
            throw new DomainException($"入库目标库位 {targetLoc.Code} 当前状态 {targetLoc.Status} 不是已锁定状态");

        await unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            targetLoc.Occupy();

            var barcode = $"PAL-{order.OrderNo}-{targetLoc.Code}";
            if (await containers.GetByBarcodeAsync(barcode, innerCt) is not null)
                barcode = $"{barcode}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";

            var inboundAt = BeijingTime.Now;
            var container = new Container(barcode, line.ItemId, line.Quantity, targetLoc.Id, inboundAt);
            await containers.AddAsync(container, innerCt);
            await unitOfWork.SaveChangesAsync(innerCt);

            await transactions.AddAsync(
                new InventoryTransaction(
                    InventoryTransactionType.Inbound,
                    line.ItemId,
                    line.Quantity,
                    container.Id,
                    fromLocationId: null,
                    toLocationId: targetLoc.Id,
                    orderNo: order.OrderNo,
                    occurredAt: inboundAt),
                innerCt);

            // 以全部入库任务是否已完成作为整单完成依据，避免前置明细容器提前出库释放库位导致订单长期滞留 Receiving
            var orderTasks = await tasks.ListByOrderNoAsync(order.OrderNo, innerCt);
            var inboundTasks = orderTasks.Where(t => t.Type == TransferTaskType.Inbound).ToList();
            if (order.Lines.All(l => l.TargetLocationId.HasValue)
                && inboundTasks.Count > 0
                && inboundTasks.All(t => t.Id == task.Id || t.Status == TransferTaskStatus.Completed))
            {
                order.Complete();
            }
        }, ct);
    }

    private async Task HandleOutboundCompletedAsync(TransferTask task, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(task.OrderNo))
            throw new DomainException($"出库任务 {task.TaskNo} 缺少关联单号");

        var order = await outboundOrders.GetByNoAsync(task.OrderNo, ct)
            ?? throw new KeyNotFoundException($"出库单 {task.OrderNo} 不存在");
        var sourceLoc = await locations.GetByCodeAsync(task.SourceCode, ct)
            ?? throw new KeyNotFoundException($"出库源库位 {task.SourceCode} 不存在");

        var line = order.Lines.FirstOrDefault(l => l.SourceLocationId == sourceLoc.Id && l.ContainerId.HasValue)
            ?? throw new DomainException($"出库单 {order.OrderNo} 未找到源库位 {sourceLoc.Code} 对应的明细");

        var container = await containers.GetByIdAsync(line.ContainerId!.Value, ct)
            ?? throw new KeyNotFoundException($"出库容器 {line.ContainerId.Value} 不存在");

        container.Ship();
        sourceLoc.Release();

        await transactions.AddAsync(
            new InventoryTransaction(
                InventoryTransactionType.Outbound,
                line.ItemId,
                line.Quantity,
                container.Id,
                fromLocationId: sourceLoc.Id,
                toLocationId: null,
                orderNo: order.OrderNo),
            ct);

        if (order.Lines.All(l => l.ContainerId.HasValue))
        {
            var allShipped = true;
            foreach (var orderLine in order.Lines)
            {
                var lineContainer = orderLine.ContainerId!.Value == container.Id
                    ? container
                    : await containers.GetByIdAsync(orderLine.ContainerId.Value, ct);

                if (lineContainer is null || lineContainer.Status != ContainerStatus.Outbound)
                {
                    allShipped = false;
                    break;
                }
            }

            if (allShipped)
                order.Complete();
        }
    }

    private async Task HandleMoveCompletedAsync(TransferTask task, CancellationToken ct)
    {
        var (moveOrder, line) = await LoadMoveOrderAndSingleLineAsync(task, "移库", ct);
        if (!line.SourceLocationId.HasValue || !line.TargetLocationId.HasValue)
            throw new DomainException($"移库单 {moveOrder.OrderNo} 明细缺少源/目标库位");

        var sourceLoc = await locations.GetByIdAsync(line.SourceLocationId.Value, ct)
            ?? throw new KeyNotFoundException($"移库源库位 {line.SourceLocationId.Value} 不存在");
        var targetLoc = await locations.GetByIdAsync(line.TargetLocationId.Value, ct)
            ?? throw new KeyNotFoundException($"移库目标库位 {line.TargetLocationId.Value} 不存在");
        var container = await containers.GetByIdAsync(line.ContainerId, ct)
            ?? throw new KeyNotFoundException($"移库容器 {line.ContainerId} 不存在");

        container.MoveTo(targetLoc.Id);
        sourceLoc.Release();
        targetLoc.Occupy();

        await transactions.AddAsync(
            new InventoryTransaction(
                InventoryTransactionType.Move,
                container.ItemId,
                container.Quantity,
                container.Id,
                fromLocationId: sourceLoc.Id,
                toLocationId: targetLoc.Id,
                orderNo: moveOrder.OrderNo),
            ct);

        moveOrder.Complete();
    }

    private async Task HandleClearanceCompletedAsync(TransferTask task, CancellationToken ct)
    {
        var (moveOrder, line) = await LoadMoveOrderAndSingleLineAsync(task, "清障", ct);
        if (!line.SourceLocationId.HasValue || !line.TargetBufferId.HasValue)
            throw new DomainException($"清障单 {moveOrder.OrderNo} 明细缺少源库位或目标缓冲位");

        var parentTaskId = task.ParentTaskId ?? moveOrder.ParentTaskId
            ?? throw new DomainException($"清障任务 {task.TaskNo} 缺少父任务编号");

        var sourceLoc = await locations.GetByIdAsync(line.SourceLocationId.Value, ct)
            ?? throw new KeyNotFoundException($"清障源库位 {line.SourceLocationId.Value} 不存在");
        var container = await containers.GetByIdAsync(line.ContainerId, ct)
            ?? throw new KeyNotFoundException($"清障容器 {line.ContainerId} 不存在");

        var targetBufferId = line.TargetBufferId.Value;
        container.StageTo(targetBufferId, sourceLoc.Id, parentTaskId);
        sourceLoc.Release();

        await transactions.AddAsync(
            new InventoryTransaction(
                InventoryTransactionType.Clearance,
                container.ItemId,
                container.Quantity,
                container.Id,
                fromLocationId: sourceLoc.Id,
                toLocationId: null,
                orderNo: moveOrder.OrderNo,
                fromBufferId: null,
                toBufferId: targetBufferId),
            ct);

        moveOrder.Complete();

        // 全部清障子任务均已完成时，解除父任务的 WaitingForClearance 门禁，允许 WCS 调度器派发主任务
        var children = await tasks.ListChildrenAsync(parentTaskId, ct);
        var clearanceChildren = children.Where(c => c.Type == TransferTaskType.Clearance).ToList();
        if (clearanceChildren.Count > 0
            && clearanceChildren.All(c => c.Id == task.Id || c.Status == TransferTaskStatus.Completed))
        {
            var parentTask = await tasks.GetByIdAsync(parentTaskId, ct);
            if (parentTask is not null
                && parentTask.WaitingForClearance
                && parentTask.Status == TransferTaskStatus.Queued)
            {
                parentTask.ClearanceFinished();
            }
        }
    }

    private async Task HandleRestoreCompletedAsync(TransferTask task, CancellationToken ct)
    {
        var (moveOrder, line) = await LoadMoveOrderAndSingleLineAsync(task, "恢复", ct);
        if (!line.SourceBufferId.HasValue || !line.TargetLocationId.HasValue)
            throw new DomainException($"恢复单 {moveOrder.OrderNo} 明细缺少源缓冲位或目标库位");

        var targetLoc = await locations.GetByIdAsync(line.TargetLocationId.Value, ct)
            ?? throw new KeyNotFoundException($"恢复目标库位 {line.TargetLocationId.Value} 不存在");
        var container = await containers.GetByIdAsync(line.ContainerId, ct)
            ?? throw new KeyNotFoundException($"恢复容器 {line.ContainerId} 不存在");

        var sourceBufferId = line.SourceBufferId.Value;
        container.RestoreTo(targetLoc.Id);
        targetLoc.Occupy();

        await transactions.AddAsync(
            new InventoryTransaction(
                InventoryTransactionType.Restore,
                container.ItemId,
                container.Quantity,
                container.Id,
                fromLocationId: null,
                toLocationId: targetLoc.Id,
                orderNo: moveOrder.OrderNo,
                fromBufferId: sourceBufferId,
                toBufferId: null),
            ct);

        moveOrder.Complete();
    }

    private async Task<(MoveOrder Order, MoveOrderLine Line)> LoadMoveOrderAndSingleLineAsync(
        TransferTask task,
        string label,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(task.OrderNo))
            throw new DomainException($"{label}任务 {task.TaskNo} 缺少关联单号");

        var moveOrder = await moveOrders.GetByNoAsync(task.OrderNo, ct)
            ?? throw new KeyNotFoundException($"{label}单 {task.OrderNo} 不存在");
        var line = moveOrder.Lines.SingleOrDefault()
            ?? throw new DomainException($"{label}单 {moveOrder.OrderNo} 明细数量异常");

        return (moveOrder, line);
    }
}
