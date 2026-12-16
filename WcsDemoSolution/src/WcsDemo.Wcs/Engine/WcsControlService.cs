using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wcs.Drivers;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

/// <summary>面向 WebApi 的设备控制、空间预约查看、出库人工确认搬离与失败任务重发服务。</summary>
public sealed class WcsControlService(
    DeviceStateStore stateStore,
    SpaceReservationManager reservations,
    IDeviceClientManager clientManager,
    IWcsEngineControl engineControl,
    ITransferTaskRepository tasks,
    ITaskEventRepository taskEvents,
    IMoveOrderRepository moveOrders,
    ILocationRepository locations,
    ILayoutRepository layouts,
    IDeviceStateSnapshotRepository snapshots,
    IOperationLogRepository operationLogs,
    ITaskCompletionCallback taskCompletionCallback,
    IWcsMonitorNotifier notifier,
    TimeProvider timeProvider,
    IServiceScopeFactory scopeFactory,
    IUnitOfWork unitOfWork) : IWcsControlService
{
    /// <inheritdoc />
    public Task<IReadOnlyList<DeviceViewDto>> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DeviceViewDto> list = stateStore.ListAll().Select(ToDto).ToArray();
        return Task.FromResult(list);
    }

    /// <inheritdoc />
    public Task<DeviceViewDto> GetDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        var state = stateStore.TryGet(deviceId.Trim())
            ?? throw new KeyNotFoundException($"设备 {deviceId} 不存在或尚未加载到当前布局");

        return Task.FromResult(ToDto(state));
    }

    /// <inheritdoc />
    public IReadOnlyList<ReservationViewDto> ListReservations() =>
        reservations.GetSnapshot()
            .Select(r => new ReservationViewDto(
                r.Resource.ToKeyString(),
                r.Resource.Type,
                r.DeviceId,
                r.TaskId,
                r.Kind,
                r.Direction.ToString(),
                r.AcquiredAt.ToOffset(BeijingTime.Offset)))
            .ToArray();

    /// <inheritdoc />
    public async Task ClearFaultAsync(
        string deviceId,
        string? operatorName = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        var normalized = deviceId.Trim();
        var state = stateStore.TryGet(normalized)
            ?? throw new KeyNotFoundException($"设备 {normalized} 不存在");

        var correlationId = $"clear-{Guid.NewGuid():N}";
        var sent = await clientManager.SendClearFaultAsync(normalized, correlationId, cancellationToken);
        if (!sent)
            throw new InvalidOperationException($"设备 {normalized} 当前离线，无法发送清故障指令");

        await operationLogs.AddAsync(
            new OperationLog("DeviceControl", $"向设备 {normalized} 发送清故障复位指令（原状态 {state.State}）", operatorName),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        engineControl.NotifyWakeup($"ClearFault:{normalized}");
    }

    /// <inheritdoc />
    public async Task QueryStatusAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        var normalized = deviceId.Trim();
        _ = stateStore.TryGet(normalized)
            ?? throw new KeyNotFoundException($"设备 {normalized} 不存在");

        var correlationId = $"query-{Guid.NewGuid():N}";
        var sent = await clientManager.SendStatusQueryAsync(normalized, correlationId, cancellationToken);
        if (!sent)
            throw new InvalidOperationException($"设备 {normalized} 当前离线，无法查询状态");
    }

    /// <inheritdoc />
    public async Task<TransferTask> RequeueTaskAsync(
        long taskId,
        string? operatorName = null,
        CancellationToken cancellationToken = default)
    {
        TransferTask? requeued = null;
        await unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            var task = await tasks.GetByIdAsync(taskId, innerCt)
                ?? throw new KeyNotFoundException($"搬运任务 {taskId} 不存在");

            if (task.Status != TransferTaskStatus.Failed)
                throw new DomainException($"任务 {task.TaskNo} 当前状态 {task.Status} 不能重新下发");

            // 已由上层单据取消导致的失败任务严禁绕过撤单状态强行重发
            if (string.Equals(task.ErrorCode, "ORDER_CANCELLED", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"任务 {task.TaskNo} 关联单据已取消，禁止重新下发");

            // 回位任务（Restore）失败若因原目标库位仍被占用，重发前须确认库位已空闲并重新加锁
            if (string.Equals(task.ErrorCode, "RESTORE_BLOCKED", StringComparison.OrdinalIgnoreCase))
            {
                var targetLoc = await locations.GetByCodeAsync(task.TargetCode, innerCt)
                    ?? throw new KeyNotFoundException($"恢复目标库位 {task.TargetCode} 不存在");
                if (targetLoc.Status != LocationStatus.Free)
                    throw new InvalidOperationException($"恢复目标库位 {targetLoc.Code} 当前状态为 {targetLoc.Status}，仍无法恢复");
                targetLoc.Lock();
            }

            if (task.Type is TransferTaskType.Move or TransferTaskType.Clearance or TransferTaskType.Restore
                && !string.IsNullOrWhiteSpace(task.OrderNo))
            {
                var moveOrder = await moveOrders.GetByNoAsync(task.OrderNo, innerCt);
                if (moveOrder is not null && moveOrder.Status == MoveOrderStatus.Failed)
                    moveOrder.Restart();
            }

            // 若父任务尚有未完成的清障子任务，重新入队后应回到 WaitingForClearance 而非直接排队
            var waitingForClearance = false;
            if (task.Type is TransferTaskType.Inbound or TransferTaskType.Outbound or TransferTaskType.Move)
            {
                var children = await tasks.ListChildrenAsync(task.Id, innerCt);
                waitingForClearance = children.Any(c =>
                    c.Type == TransferTaskType.Clearance && c.Status != TransferTaskStatus.Completed);
            }

            task.Requeue(waitingForClearance);

            await taskEvents.AddAsync(
                new TaskEvent(task.Id, TaskEventType.Fault, $"人工清障后重新下发（操作人：{operatorName ?? "system"}）"),
                innerCt);
            await operationLogs.AddAsync(
                new OperationLog("TaskRequeue", $"重新下发失败任务 {task.TaskNo}", operatorName),
                innerCt);
            await unitOfWork.SaveChangesAsync(innerCt);
            requeued = task;
        }, cancellationToken);

        engineControl.NotifyWakeup($"Requeue:{requeued!.Id}");
        return requeued;
    }

    /// <inheritdoc />
    public async Task<TransferTask> ConfirmTaskPickupAsync(
        long taskId,
        string? operatorName = null,
        CancellationToken cancellationToken = default)
    {
        var handledByEngine = await engineControl.ConfirmConveyorPickupAsync(taskId, operatorName, cancellationToken);
        if (handledByEngine)
        {
            // 使用新作用域读取最新已落库的任务状态，避免当前上下文缓存到旧实体快照
            using var freshScope = scopeFactory.CreateScope();
            var freshTasks = freshScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            return await freshTasks.GetByIdAsync(taskId, cancellationToken)
                ?? throw new KeyNotFoundException($"搬运任务 {taskId} 不存在");
        }

        // WCS 引擎未启用时在当前作用域直接完成确认闭环
        var task = await tasks.GetByIdAsync(taskId, cancellationToken)
            ?? throw new KeyNotFoundException($"搬运任务 {taskId} 不存在");

        if (task.Status != TransferTaskStatus.WaitingPickup)
            throw new DomainException($"任务 {task.TaskNo} 当前状态 {task.Status} 不能确认取货");

        task.ConfirmPickup();
        await operationLogs.AddAsync(
            new OperationLog("TransferTask", $"人工确认出库搬离：任务 {task.TaskNo}（出库口 {task.TargetCode}）", operatorName),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var targetConveyorId = task.TargetCode?.Trim();
        if (!string.IsNullOrWhiteSpace(targetConveyorId))
            reservations.ReleaseConveyorPort(targetConveyorId, task.Id);
        await taskCompletionCallback.OnTaskCompletedAsync(task.Id, cancellationToken);

        await notifier.NotifyTaskCompletedAsync(new TaskTerminalEvent(
            task.Id, task.TaskNo, task.Type, TransferTaskStatus.Completed,
            null, BeijingTime.FromDateTimeOffset(timeProvider.GetUtcNow())), cancellationToken);

        return task;
    }

    /// <inheritdoc />
    public async Task<TransferTask> ConfirmConveyorPickupAsync(
        string deviceId,
        string? operatorName = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        var normalized = deviceId.Trim();
        var waiting = await tasks.ListWaitingPickupAsync(cancellationToken);
        var targetTask = waiting.FirstOrDefault(t =>
            t.Type == TransferTaskType.Outbound
            && string.Equals(t.TargetCode?.Trim(), normalized, StringComparison.OrdinalIgnoreCase))
            ?? throw new DomainException($"出库口 {normalized} 当前没有等待确认搬离的出库任务");

        return await ConfirmTaskPickupAsync(targetTask.Id, operatorName, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DeviceViewDto> ResetDeviceAsync(
        string deviceId,
        string? operatorName = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        var normalized = deviceId.Trim();
        var handledByEngine = await engineControl.ResetDeviceAsync(normalized, cancellationToken);
        if (handledByEngine)
        {
            await operationLogs.AddAsync(
                new OperationLog("DeviceControl", $"人工复位设备 {normalized} 至默认状态", operatorName),
                cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            var current = stateStore.TryGet(normalized)
                ?? throw new KeyNotFoundException($"设备 {normalized} 不存在");
            return ToDto(current);
        }

        // WCS 引擎未启用时的快照回退路径
        var device = await FindActiveLayoutDeviceAsync(normalized, cancellationToken)
            ?? throw new KeyNotFoundException($"设备 {normalized} 不存在或尚未加载到当前布局");

        if (device.Kind == DeviceKind.Conveyor)
        {
            var waiting = await tasks.ListWaitingPickupAsync(cancellationToken);
            if (waiting.Any(t => t.Type == TransferTaskType.Outbound
                && string.Equals(t.TargetCode?.Trim(), device.DeviceId, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"出库口 {device.DeviceId} 存在等待人工确认搬离的任务，请先确认搬离后再复位");
            }
        }

        IReadOnlyList<DeviceRuntimeState> unboundShuttles = [];
        switch (device.Kind)
        {
            case DeviceKind.Shuttle:
                reservations.ReleaseAllForDevice(device.DeviceId);
                reservations.ReleaseChargingStationsForDevice(device.DeviceId);
                reservations.RegisterPhysicalCell(device.DeviceId, new GridCoord(device.Layer, device.Row, device.Column));
                break;
            case DeviceKind.Lift:
                reservations.ReleaseHoistAll(device.DeviceId);
                unboundShuttles = stateStore.ClearShuttleHoistBindings(device.DeviceId);
                break;
            case DeviceKind.Conveyor:
                reservations.ReleaseConveyorPort(device.DeviceId);
                break;
        }

        var restored = stateStore.ResetDeviceToDefault(device, overrideState: DeviceRunState.Idle);
        await UpsertSnapshotAsync(restored, cancellationToken);
        foreach (var unbound in unboundShuttles)
            await UpsertSnapshotAsync(unbound, cancellationToken);

        await operationLogs.AddAsync(
            new OperationLog("DeviceControl", $"人工复位设备 {device.DeviceId} 至默认状态", operatorName),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        await notifier.NotifyDeviceStatusChangedAsync(ToStatusEvent(restored), cancellationToken);
        foreach (var unbound in unboundShuttles)
            await notifier.NotifyDeviceStatusChangedAsync(ToStatusEvent(unbound), cancellationToken);

        return ToDto(restored);
    }

    /// <inheritdoc />
    public async Task<DeviceViewDto> UpdateConveyorStateAsync(
        string deviceId,
        DeviceRunState state,
        bool isLoaded,
        string? operatorName = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");
        if (state is not (DeviceRunState.Idle or DeviceRunState.Fault))
            throw new DomainException("输送线手动覆盖仅支持 Idle 或 Fault 状态");

        var normalized = deviceId.Trim();
        var handledByEngine = await engineControl.UpdateConveyorStateAsync(normalized, state, isLoaded, cancellationToken);
        if (handledByEngine)
        {
            await operationLogs.AddAsync(
                new OperationLog("DeviceControl", $"人工覆盖输送线 {normalized} 状态（State={state}, IsLoaded={isLoaded}）", operatorName),
                cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            var current = stateStore.TryGet(normalized)
                ?? throw new KeyNotFoundException($"设备 {normalized} 不存在");
            return ToDto(current);
        }

        // WCS 引擎未启用时的快照回退路径
        var device = await FindActiveLayoutDeviceAsync(normalized, cancellationToken)
            ?? throw new KeyNotFoundException($"设备 {normalized} 不存在或尚未加载到当前布局");

        if (device.Kind != DeviceKind.Conveyor)
            throw new DomainException($"设备 {device.DeviceId} 不是输送线，无法修改输送线状态");

        if (!isLoaded)
        {
            var waiting = await tasks.ListWaitingPickupAsync(cancellationToken);
            if (waiting.Any(t => t.Type == TransferTaskType.Outbound
                && string.Equals(t.TargetCode?.Trim(), device.DeviceId, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"出库口 {device.DeviceId} 存在等待人工确认搬离的任务，不能将载货状态置为空");
            }
        }

        var updated = stateStore.ApplyConveyorManualState(device.DeviceId, state, isLoaded, device)!;
        await UpsertSnapshotAsync(updated, cancellationToken);

        await operationLogs.AddAsync(
            new OperationLog("DeviceControl", $"人工覆盖输送线 {device.DeviceId} 状态（State={state}, IsLoaded={isLoaded}）", operatorName),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        await notifier.NotifyDeviceStatusChangedAsync(ToStatusEvent(updated), cancellationToken);
        return ToDto(updated);
    }

    private async Task<DeviceInstance?> FindActiveLayoutDeviceAsync(string deviceId, CancellationToken ct)
    {
        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        if (warehouse is null)
            return null;
        var version = await layouts.GetCurrentVersionAsync(warehouse.Id, ct);
        if (version is null)
            return null;
        var devices = await layouts.ListDeviceInstancesAsync(version.Id, ct);
        return devices.FirstOrDefault(d => string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
    }

    private Task UpsertSnapshotAsync(DeviceRuntimeState runtime, CancellationToken ct)
    {
        var inHoist = runtime.InHoist && !string.IsNullOrWhiteSpace(runtime.HoistId);
        var snap = new DeviceStateSnapshot(runtime.DeviceId, runtime.Kind);
        snap.Update(
            runtime.State,
            runtime.BatteryLevel,
            runtime.Position?.Row,
            runtime.Position?.Column,
            runtime.Position?.Layer,
            runtime.IsLoaded,
            inHoist,
            inHoist ? runtime.HoistId : null,
            runtime.ChargingState,
            runtime.Kind);
        return snapshots.UpsertAsync(snap, ct);
    }

    private static DeviceStatusChangedEvent ToStatusEvent(DeviceRuntimeState s) => new(
        s.DeviceId,
        s.Kind,
        s.State,
        s.BatteryLevel,
        s.ChargingState,
        s.Position?.Row,
        s.Position?.Column,
        s.Position?.Layer,
        s.IsLoaded,
        s.InHoist,
        s.HoistId,
        BeijingTime.FromDateTimeOffset(s.UpdatedAt));

    private static DeviceViewDto ToDto(DeviceRuntimeState s) => new(
        s.DeviceId,
        s.Kind,
        s.Port,
        s.IsConnected,
        s.State,
        s.BatteryLevel,
        s.ChargingState,
        s.Position?.Layer is not null ? s.Position.Value.Row : null,
        s.Position?.Layer is not null ? s.Position.Value.Column : null,
        s.Position?.Layer,
        s.IsLoaded,
        s.InHoist,
        s.HoistId,
        s.UpdatedAt.ToOffset(BeijingTime.Offset));
}
