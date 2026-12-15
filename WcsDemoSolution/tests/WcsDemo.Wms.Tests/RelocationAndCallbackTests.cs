using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemo.Wms.Tests.TestDoubles;

namespace WcsDemo.Wms.Tests;

public sealed class RelocationAndCallbackTests
{
    private static (ReachabilityService Reachability, RelocationService Relocation, WmsTaskCompletionCallback Callback)
        CreateServices(InMemoryWmsTestContext ctx)
    {
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var relocation = new RelocationService(
            ctx.MoveOrders,
            ctx.Containers,
            ctx.Locations,
            ctx.Layouts,
            ctx.Tasks,
            ctx.TaskEvents,
            ctx.OperationLogs,
            reachability,
            ctx.UnitOfWork);
        var callback = new WmsTaskCompletionCallback(
            ctx.Tasks,
            ctx.InboundOrders,
            ctx.OutboundOrders,
            ctx.MoveOrders,
            ctx.Containers,
            ctx.Locations,
            ctx.Transactions,
            ctx.TaskEvents,
            ctx.OperationLogs,
            relocation,
            ctx.UnitOfWork);
        return (reachability, relocation, callback);
    }

    private static async Task<(Item Item, Container Container)> SeedOccupiedAsync(
        InMemoryWmsTestContext ctx,
        Location location,
        string barcode,
        Item? existingItem = null)
    {
        var item = existingItem;
        if (item is null)
        {
            item = new Item($"SKU-{barcode}", $"物料-{barcode}");
            await ctx.Items.AddAsync(item);
            await ctx.Db.SaveChangesAsync();
        }

        location.Occupy();
        var container = new Container(barcode, item.Id, 5, location.Id);
        await ctx.Containers.AddAsync(container);
        await ctx.Db.SaveChangesAsync();
        return (item, container);
    }

    [Fact]
    public async Task Move_DirectReachable_CreatesOrderAndCompletesViaCallback()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync();
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var (_, container) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var (_, relocation, callback) = CreateServices(ctx);

        var moveOrder = await relocation.CreateAndStartAsync(container.Id, loc22.Id, "operator-a");

        Assert.Equal(MoveOrderStatus.Executing, moveOrder.Status);
        Assert.Null(moveOrder.ParentTaskId);
        Assert.StartsWith("MOV-", moveOrder.OrderNo);
        Assert.True(moveOrder.OrderNo.Length <= 32);
        var line = Assert.Single(moveOrder.Lines);
        Assert.Equal(container.Id, line.ContainerId);
        Assert.Equal(loc21.Id, line.SourceLocationId);
        Assert.Equal(loc22.Id, line.TargetLocationId);

        Assert.Equal(LocationStatus.Reserved, loc21.Status);
        Assert.Equal(LocationStatus.Locked, loc22.Status);

        var tasks = await ctx.Tasks.ListAllAsync();
        var moveTask = Assert.Single(tasks);
        Assert.Equal(TransferTaskType.Move, moveTask.Type);
        Assert.Equal(TransferTaskStatus.Queued, moveTask.Status);
        Assert.Equal(50, moveTask.Priority);
        Assert.False(moveTask.WaitingForClearance);
        Assert.Equal(loc21.Code, moveTask.SourceCode);
        Assert.Equal(loc22.Code, moveTask.TargetCode);
        Assert.Equal(moveOrder.OrderNo, moveTask.OrderNo);

        await callback.OnTaskCompletedAsync(moveTask.Id);

        Assert.Equal(TransferTaskStatus.Completed, moveTask.Status);
        Assert.Equal(LocationStatus.Free, loc21.Status);
        Assert.Equal(LocationStatus.Occupied, loc22.Status);
        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(loc22.Id, container.LocationId);
        Assert.Equal(MoveOrderStatus.Completed, moveOrder.Status);

        var txList = await ctx.Transactions.ListByContainerAsync(container.Id);
        var tx = Assert.Single(txList);
        Assert.Equal(InventoryTransactionType.Move, tx.Type);
        Assert.Equal(loc21.Id, tx.FromLocationId);
        Assert.Equal(loc22.Id, tx.ToLocationId);
        Assert.Equal(moveOrder.OrderNo, tx.OrderNo);
    }

    [Fact]
    public async Task Move_WithBlindAlleyClearance_UnblocksParentAndRestoresLifo()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 2);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var loc24 = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;
        var (item, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var (_, c22) = await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);
        var (_, c23) = await SeedOccupiedAsync(ctx, loc23, "CTN-23", item);
        var buffers = await ctx.Layouts.ListBufferPositionsAsync(versionId);
        var buf14 = buffers.Single(b => b.Column == 4);
        var buf12 = buffers.Single(b => b.Column == 2);
        var (_, relocation, callback) = CreateServices(ctx);

        // 将 (2,3) 移库至 (2,4)，需依次清障 (2,1)->(1,4) 与 (2,2)->(1,2)
        var moveOrder = await relocation.CreateAndStartAsync(c23.Id, loc24.Id, "operator-b");
        var allTasks = await ctx.Tasks.ListAllAsync();
        var parentTask = allTasks.Single(t => t.Type == TransferTaskType.Move);

        Assert.True(parentTask.WaitingForClearance);
        Assert.Equal(LocationStatus.Reserved, loc21.Status);
        Assert.Equal(LocationStatus.Reserved, loc22.Status);
        Assert.Equal(LocationStatus.Reserved, loc23.Status);
        Assert.Equal(LocationStatus.Locked, loc24.Status);

        var clearanceTasks = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Where(t => t.Type == TransferTaskType.Clearance)
            .OrderBy(t => t.Id)
            .ToList();
        Assert.Equal(2, clearanceTasks.Count);
        Assert.All(clearanceTasks, ct => Assert.Equal(parentTask.Priority + 30, ct.Priority));
        Assert.Equal(buf14.Code, clearanceTasks[0].TargetCode);
        Assert.Equal(buf12.Code, clearanceTasks[1].TargetCode);

        var clrOrders = (await ctx.MoveOrders.ListAllAsync())
            .Where(o => o.ParentTaskId == parentTask.Id)
            .ToList();
        Assert.Equal(2, clrOrders.Count);

        var parentEvents = await ctx.TaskEvents.ListByTaskAsync(parentTask.Id);
        Assert.Contains(parentEvents, e => e.Type == TaskEventType.Clearance);

        // 第 1 个清障完成：父任务仍处于等待清障
        await callback.OnTaskCompletedAsync(clearanceTasks[0].Id);
        Assert.Equal(ContainerStatus.Staged, c21.Status);
        Assert.Equal(buf14.Id, c21.StagingBufferId);
        Assert.Equal(loc21.Id, c21.OriginalLocationId);
        Assert.Equal(parentTask.Id, c21.StagedByTaskId);
        Assert.Equal(LocationStatus.Free, loc21.Status);
        Assert.True(parentTask.WaitingForClearance);

        var clrTx1 = Assert.Single(await ctx.Transactions.ListByContainerAsync(c21.Id));
        Assert.Equal(InventoryTransactionType.Clearance, clrTx1.Type);
        Assert.Equal(loc21.Id, clrTx1.FromLocationId);
        Assert.Equal(buf14.Id, clrTx1.ToBufferId);

        // 第 2 个清障完成：解除父任务等待
        await callback.OnTaskCompletedAsync(clearanceTasks[1].Id);
        Assert.Equal(ContainerStatus.Staged, c22.Status);
        Assert.Equal(buf12.Id, c22.StagingBufferId);
        Assert.Equal(loc22.Id, c22.OriginalLocationId);
        Assert.Equal(LocationStatus.Free, loc22.Status);
        Assert.False(parentTask.WaitingForClearance);

        // 父任务完成：原移库落账，并按 LIFO（先 c22 后 c21）生成恢复任务
        await callback.OnTaskCompletedAsync(parentTask.Id);
        Assert.Equal(TransferTaskStatus.Completed, parentTask.Status);
        Assert.Equal(MoveOrderStatus.Completed, moveOrder.Status);
        Assert.Equal(loc24.Id, c23.LocationId);
        Assert.Equal(LocationStatus.Free, loc23.Status);
        Assert.Equal(LocationStatus.Occupied, loc24.Status);

        var restoreTasks = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Where(t => t.Type == TransferTaskType.Restore)
            .OrderBy(t => t.Id)
            .ToList();
        Assert.Equal(2, restoreTasks.Count);
        Assert.All(restoreTasks, rt => Assert.Equal(70, rt.Priority));
        Assert.Equal(buf12.Code, restoreTasks[0].SourceCode);
        Assert.Equal(loc22.Code, restoreTasks[0].TargetCode);
        Assert.Equal(buf14.Code, restoreTasks[1].SourceCode);
        Assert.Equal(loc21.Code, restoreTasks[1].TargetCode);
        Assert.Equal(LocationStatus.Locked, loc22.Status);
        Assert.Equal(LocationStatus.Locked, loc21.Status);

        parentEvents = await ctx.TaskEvents.ListByTaskAsync(parentTask.Id);
        Assert.Contains(parentEvents, e => e.Type == TaskEventType.Restore);

        // 依次回调恢复任务完成
        await callback.OnTaskCompletedAsync(restoreTasks[0].Id);
        Assert.Equal(ContainerStatus.InStock, c22.Status);
        Assert.Equal(loc22.Id, c22.LocationId);
        Assert.Null(c22.StagingBufferId);
        Assert.Null(c22.OriginalLocationId);
        Assert.Null(c22.StagedByTaskId);
        Assert.Equal(LocationStatus.Occupied, loc22.Status);

        var rstTx22 = (await ctx.Transactions.ListByContainerAsync(c22.Id))
            .First(t => t.Type == InventoryTransactionType.Restore);
        Assert.Equal(buf12.Id, rstTx22.FromBufferId);
        Assert.Equal(loc22.Id, rstTx22.ToLocationId);

        await callback.OnTaskCompletedAsync(restoreTasks[1].Id);
        Assert.Equal(ContainerStatus.InStock, c21.Status);
        Assert.Equal(loc21.Id, c21.LocationId);
        Assert.Equal(LocationStatus.Occupied, loc21.Status);
    }

    [Fact]
    public async Task TryTriggerRestore_WhenOriginalLocationOccupiedOrPathBlocked_MarksRestoreFailedWithoutRollback()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var (item, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var (_, c22) = await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);
        var buf14 = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).Single();
        var (_, relocation, callback) = CreateServices(ctx);

        // 将 (2,2) 移至 (2,3)，生成 (2,1) 清障任务
        var moveOrder = await relocation.CreateAndStartAsync(c22.Id, loc23.Id, "operator-c");
        var parentTask = (await ctx.Tasks.ListAllAsync()).Single(t => t.Type == TransferTaskType.Move);
        var clrTask = Assert.Single(await ctx.Tasks.ListChildrenAsync(parentTask.Id));

        await callback.OnTaskCompletedAsync(clrTask.Id);
        Assert.Equal(ContainerStatus.Staged, c21.Status);
        Assert.Equal(LocationStatus.Free, loc21.Status);

        // 在恢复前人为占用原库位 (2,1)，模拟恢复目标不可用
        await SeedOccupiedAsync(ctx, loc21, "CTN-INTRUDER", item);

        await callback.OnTaskCompletedAsync(parentTask.Id);

        // 父任务与已完成的清障不回滚
        Assert.Equal(TransferTaskStatus.Completed, parentTask.Status);
        Assert.Equal(MoveOrderStatus.Completed, moveOrder.Status);
        Assert.Equal(ContainerStatus.Staged, c21.Status);
        Assert.Equal(buf14.Id, c21.StagingBufferId);

        var restoreTask = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Single(t => t.Type == TransferTaskType.Restore);
        Assert.Equal(TransferTaskStatus.Failed, restoreTask.Status);
        Assert.Equal("RESTORE_BLOCKED", restoreTask.ErrorCode);

        var restoreOrder = (await ctx.MoveOrders.GetByNoAsync(restoreTask.OrderNo!))!;
        Assert.Equal(MoveOrderStatus.Failed, restoreOrder.Status);

        var events = await ctx.TaskEvents.ListByTaskAsync(parentTask.Id);
        Assert.Contains(events, e => e.Type == TaskEventType.Fault && e.Detail.Contains("RESTORE_BLOCKED"));

        var logs = await ctx.OperationLogs.ListRecentAsync(20);
        Assert.Contains(logs, l => l.Category == "RestoreBlocked");
    }

    [Fact]
    public async Task TryTriggerRestore_WhenOriginalLocationFreeButPathBlocked_MarksRestoreFailed()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var loc24 = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;
        var (item, c22) = await SeedOccupiedAsync(ctx, loc22, "CTN-22");
        var (_, c23) = await SeedOccupiedAsync(ctx, loc23, "CTN-23", item);
        var buf14 = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).Single();

        // 构造已完成清障的场景：c22 已暂存至 buf14，原库位 loc22 为 Free，
        // 但恢复前 loc21 被新容器占用导致 buf14 -> loc22 拓扑受阻
        loc22.Release();
        var moveOrder = new MoveOrder("MOV-BLK-001");
        moveOrder.AddLine(c23.Id, loc23.Id, loc24.Id);
        moveOrder.Start();
        loc23.Reserve();
        loc24.Lock();
        await ctx.MoveOrders.AddAsync(moveOrder);

        var parentTask = new TransferTask("TSK-BLK-001", TransferTaskType.Move, 50, loc23.Code, loc24.Code, moveOrder.OrderNo);
        await ctx.Tasks.AddAsync(parentTask);
        await ctx.Db.SaveChangesAsync();

        c22.StageTo(buf14.Id, loc22.Id, parentTask.Id);
        await SeedOccupiedAsync(ctx, loc21, "CTN-BLOCK-21", item);

        var (_, _, callback) = CreateServices(ctx);
        await callback.OnTaskCompletedAsync(parentTask.Id);

        Assert.Equal(TransferTaskStatus.Completed, parentTask.Status);
        Assert.Equal(LocationStatus.Free, loc22.Status);
        Assert.Equal(ContainerStatus.Staged, c22.Status);

        var restoreTask = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Single(t => t.Type == TransferTaskType.Restore);
        Assert.Equal(TransferTaskStatus.Failed, restoreTask.Status);
        Assert.Equal("RESTORE_BLOCKED", restoreTask.ErrorCode);
    }

    [Fact]
    public async Task OnTaskCompletedAsync_InboundWithStagedBlocker_TriggersRestore()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var buf14 = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).Single();
        var (item, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");

        var inOrder = new InboundOrder("IN-RST-001");
        var line = inOrder.AddLine(item.Id, 10);
        line.AssignTarget(loc22.Id);
        loc22.Lock();
        inOrder.StartReceiving();
        await ctx.InboundOrders.AddAsync(inOrder);

        var inTask = new TransferTask("TSK-IN-RST-1", TransferTaskType.Inbound, 50, "CONVEYOR-01", loc22.Code, inOrder.OrderNo);
        await ctx.Tasks.AddAsync(inTask);
        await ctx.Db.SaveChangesAsync();

        // 模拟 c21 已为该入库父任务清障暂存到 buf14，loc21 已释放
        c21.StageTo(buf14.Id, loc21.Id, inTask.Id);
        loc21.Release();
        await ctx.Db.SaveChangesAsync();

        var (_, _, callback) = CreateServices(ctx);
        await callback.OnTaskCompletedAsync(inTask.Id);

        Assert.Equal(InboundOrderStatus.Completed, inOrder.Status);
        var restoreTask = Assert.Single(await ctx.Tasks.ListChildrenAsync(inTask.Id));
        Assert.Equal(TransferTaskType.Restore, restoreTask.Type);
        Assert.Equal(TransferTaskStatus.Queued, restoreTask.Status);
        Assert.Equal(buf14.Code, restoreTask.SourceCode);
        Assert.Equal(loc21.Code, restoreTask.TargetCode);
        Assert.Equal(LocationStatus.Locked, loc21.Status);
    }

    [Fact]
    public async Task OnTaskFailedAsync_ClearanceTask_FailsOrderAndLogsWithoutRollback()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 2);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var loc24 = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;
        var (item, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);
        var (_, c23) = await SeedOccupiedAsync(ctx, loc23, "CTN-23", item);
        _ = versionId;
        var (_, relocation, callback) = CreateServices(ctx);

        await relocation.CreateAndStartAsync(c23.Id, loc24.Id, "operator-d");
        var parentTask = (await ctx.Tasks.ListAllAsync()).Single(t => t.Type == TransferTaskType.Move);
        var clearanceTasks = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Where(t => t.Type == TransferTaskType.Clearance)
            .OrderBy(t => t.Id)
            .ToList();

        // 第 1 个清障成功，第 2 个清障失败
        await callback.OnTaskCompletedAsync(clearanceTasks[0].Id);
        await callback.OnTaskFailedAsync(clearanceTasks[1].Id, "DEVICE_FAULT");

        Assert.Equal(TransferTaskStatus.Completed, clearanceTasks[0].Status);
        Assert.Equal(ContainerStatus.Staged, c21.Status);
        Assert.Equal(LocationStatus.Free, loc21.Status);

        Assert.Equal(TransferTaskStatus.Failed, clearanceTasks[1].Status);
        Assert.Equal("DEVICE_FAULT", clearanceTasks[1].ErrorCode);
        var failedClrOrder = (await ctx.MoveOrders.GetByNoAsync(clearanceTasks[1].OrderNo!))!;
        Assert.Equal(MoveOrderStatus.Failed, failedClrOrder.Status);

        var completedClrOrder = (await ctx.MoveOrders.GetByNoAsync(clearanceTasks[0].OrderNo!))!;
        Assert.Equal(MoveOrderStatus.Completed, completedClrOrder.Status);
        Assert.True(parentTask.WaitingForClearance);

        var events = await ctx.TaskEvents.ListByTaskAsync(clearanceTasks[1].Id);
        Assert.Contains(events, e => e.Type == TaskEventType.Fault && e.Detail == "DEVICE_FAULT");

        var logs = await ctx.OperationLogs.ListRecentAsync(20);
        Assert.Contains(logs, l => l.Category == "TaskFault" && l.Message.Contains("DEVICE_FAULT"));
    }

    [Fact]
    public async Task OnTaskCompletedAsync_MultiLineInboundAndOutbound_CompletesOrderOnlyAfterAllLinesDone()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync();
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var item = new Item("SKU-MULTI", "多行测试物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (_, _, callback) = CreateServices(ctx);

        // 多行入库单
        var inOrder = new InboundOrder("IN-MULTI-001");
        var inLine1 = inOrder.AddLine(item.Id, 10);
        var inLine2 = inOrder.AddLine(item.Id, 20);
        inLine1.AssignTarget(loc21.Id);
        inLine2.AssignTarget(loc22.Id);
        loc21.Lock();
        loc22.Lock();
        inOrder.StartReceiving();
        await ctx.InboundOrders.AddAsync(inOrder);

        var inTask1 = new TransferTask("TSK-IN-1", TransferTaskType.Inbound, 50, "CONVEYOR-01", loc21.Code, inOrder.OrderNo);
        var inTask2 = new TransferTask("TSK-IN-2", TransferTaskType.Inbound, 50, "CONVEYOR-01", loc22.Code, inOrder.OrderNo);
        await ctx.Tasks.AddAsync(inTask1);
        await ctx.Tasks.AddAsync(inTask2);
        await ctx.Db.SaveChangesAsync();

        await callback.OnTaskCompletedAsync(inTask1.Id);
        Assert.Equal(LocationStatus.Occupied, loc21.Status);
        Assert.Equal(InboundOrderStatus.Receiving, inOrder.Status);
        var c1 = await ctx.Containers.GetByLocationAsync(loc21.Id);
        Assert.NotNull(c1);
        Assert.Equal($"PAL-{inOrder.OrderNo}-{loc21.Code}", c1.Barcode);

        await callback.OnTaskCompletedAsync(inTask2.Id);
        Assert.Equal(LocationStatus.Occupied, loc22.Status);
        Assert.Equal(InboundOrderStatus.Completed, inOrder.Status);
        var c2 = await ctx.Containers.GetByLocationAsync(loc22.Id);
        Assert.NotNull(c2);

        // 多行出库单
        var outOrder = new OutboundOrder("OUT-MULTI-001");
        var outLine1 = outOrder.AddLine(item.Id, 10);
        var outLine2 = outOrder.AddLine(item.Id, 20);
        outLine1.Reserve(c1.Id, loc21.Id);
        outLine2.Reserve(c2.Id, loc22.Id);
        loc21.Reserve();
        loc22.Reserve();
        outOrder.Allocate();
        outOrder.StartPicking();
        await ctx.OutboundOrders.AddAsync(outOrder);

        var outTask1 = new TransferTask("TSK-OUT-1", TransferTaskType.Outbound, 60, loc21.Code, "CONVEYOR-01", outOrder.OrderNo);
        var outTask2 = new TransferTask("TSK-OUT-2", TransferTaskType.Outbound, 60, loc22.Code, "CONVEYOR-01", outOrder.OrderNo);
        await ctx.Tasks.AddAsync(outTask1);
        await ctx.Tasks.AddAsync(outTask2);
        await ctx.Db.SaveChangesAsync();

        await callback.OnTaskCompletedAsync(outTask1.Id);
        Assert.Equal(ContainerStatus.Outbound, c1.Status);
        Assert.Equal(LocationStatus.Free, loc21.Status);
        Assert.Equal(OutboundOrderStatus.Picking, outOrder.Status);

        await callback.OnTaskCompletedAsync(outTask2.Id);
        Assert.Equal(ContainerStatus.Outbound, c2.Status);
        Assert.Equal(LocationStatus.Free, loc22.Status);
        Assert.Equal(OutboundOrderStatus.Completed, outOrder.Status);
    }

    [Fact]
    public async Task OnTaskCompletedAsync_ChargeAndLeaveCharger_AreIgnoredSafely()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var (_, _, callback) = CreateServices(ctx);
        var chargeTask = new TransferTask("TSK-CHG-1", TransferTaskType.Charge, 90, "R1-C01-L01", "CHG-L1");
        var leaveTask = new TransferTask("TSK-LV-1", TransferTaskType.LeaveCharger, 90, "CHG-L1", "R1-C01-L01");
        await ctx.Tasks.AddAsync(chargeTask);
        await ctx.Tasks.AddAsync(leaveTask);
        await ctx.Db.SaveChangesAsync();

        await callback.OnTaskCompletedAsync(chargeTask.Id);
        await callback.OnTaskCompletedAsync(leaveTask.Id);
    }

    [Fact]
    public async Task OnTaskCompletedAsync_LeaveConveyorAndYield_NoOpsWithoutMutatingInventory()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync();
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var (_, container) = await SeedOccupiedAsync(ctx, loc21, "CTN-KEEP");
        var (_, _, callback) = CreateServices(ctx);

        var leaveConveyorTask = new TransferTask(
            "TSK-LVC-1", TransferTaskType.LeaveConveyor, 88,
            "CONVEYOR-01", "R1-C01-L01", orderNo: "SHUTTLE-01");
        var yieldTask = new TransferTask(
            "TSK-YLD-1", TransferTaskType.Yield, 60,
            "R1-C02-L01", "R1-C01-L01", orderNo: "SHUTTLE-01");
        await ctx.Tasks.AddAsync(leaveConveyorTask);
        await ctx.Tasks.AddAsync(yieldTask);
        await ctx.Db.SaveChangesAsync();

        await callback.OnTaskCompletedAsync(leaveConveyorTask.Id);
        await callback.OnTaskCompletedAsync(yieldTask.Id);

        Assert.Equal(LocationStatus.Occupied, loc21.Status);
        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(loc21.Id, container.LocationId);
        Assert.Empty(await ctx.Transactions.ListByContainerAsync(container.Id));
    }

    [Fact]
    public async Task CreateAndStartAsync_WhenUnreachableOrInvalidState_ThrowsDomainExceptionWithoutMutating()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var loc24 = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;
        var (item, _) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);
        var (_, c23) = await SeedOccupiedAsync(ctx, loc23, "CTN-23", item);
        var (_, relocation, _) = CreateServices(ctx);

        // 2 个阻挡但仅 1 个缓冲位 -> 清障规划失败，不能修改库位状态
        await Assert.ThrowsAsync<DomainException>(() =>
            relocation.CreateAndStartAsync(c23.Id, loc24.Id, "operator-e"));

        Assert.Equal(LocationStatus.Occupied, loc23.Status);
        Assert.Equal(LocationStatus.Free, loc24.Status);
        Assert.Empty(await ctx.MoveOrders.ListAllAsync());
        Assert.Empty(await ctx.Tasks.ListAllAsync());
    }

    [Fact]
    public async Task TryTriggerRestore_RestoresInTrueLifoOrder_EvenWhenDeeperContainerHasLowerId()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 2);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var loc24 = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;

        // 故意先入库深位容器 cDeep（R2-C02-L01），再入库前位阻挡容器 cFront（R2-C01-L01），确保 cDeep.Id < cFront.Id
        var (item, cDeep) = await SeedOccupiedAsync(ctx, loc22, "CTN-DEEP");
        var (_, cFront) = await SeedOccupiedAsync(ctx, loc21, "CTN-FRONT", item);
        var (_, cTarget) = await SeedOccupiedAsync(ctx, loc23, "CTN-TARGET", item);
        Assert.True(cDeep.Id < cFront.Id);

        var buffers = await ctx.Layouts.ListBufferPositionsAsync(versionId);
        var buf14 = buffers.Single(b => b.Column == 4);
        var buf12 = buffers.Single(b => b.Column == 2);
        var (_, relocation, callback) = CreateServices(ctx);

        await relocation.CreateAndStartAsync(cTarget.Id, loc24.Id, "operator-lifo");
        var parentTask = (await ctx.Tasks.ListAllAsync()).Single(t => t.Type == TransferTaskType.Move);
        var clearanceTasks = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Where(t => t.Type == TransferTaskType.Clearance)
            .OrderBy(t => t.Id)
            .ToList();
        Assert.Equal(2, clearanceTasks.Count);

        // 先清障 cFront（R2-C01-L01 -> buf14），后清障 cDeep（R2-C02-L01 -> buf12）
        await callback.OnTaskCompletedAsync(clearanceTasks[0].Id);
        await Task.Delay(20);
        await callback.OnTaskCompletedAsync(clearanceTasks[1].Id);

        // 完成主移库任务触发 LIFO 恢复：应先恢复 cDeep（R2-C02-L01），再恢复 cFront（R2-C01-L01）
        await callback.OnTaskCompletedAsync(parentTask.Id);

        var restoreTasks = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Where(t => t.Type == TransferTaskType.Restore)
            .OrderBy(t => t.Id)
            .ToList();
        Assert.Equal(2, restoreTasks.Count);
        Assert.All(restoreTasks, rt => Assert.Equal(TransferTaskStatus.Queued, rt.Status));
        Assert.Equal(buf12.Code, restoreTasks[0].SourceCode);
        Assert.Equal(loc22.Code, restoreTasks[0].TargetCode);
        Assert.Equal(buf14.Code, restoreTasks[1].SourceCode);
        Assert.Equal(loc21.Code, restoreTasks[1].TargetCode);

        await callback.OnTaskCompletedAsync(restoreTasks[0].Id);
        await callback.OnTaskCompletedAsync(restoreTasks[1].Id);

        Assert.Equal(ContainerStatus.InStock, cDeep.Status);
        Assert.Equal(loc22.Id, cDeep.LocationId);
        Assert.Equal(ContainerStatus.InStock, cFront.Status);
        Assert.Equal(loc21.Id, cFront.LocationId);
    }

    [Fact]
    public async Task OnTaskCompletedAsync_ClearanceAfterParentFailed_PersistsStagingWithoutThrowing()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var (item, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var (_, c22) = await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);
        var (_, relocation, callback) = CreateServices(ctx);

        await relocation.CreateAndStartAsync(c22.Id, loc23.Id, "operator-f");
        var parentTask = (await ctx.Tasks.ListAllAsync()).Single(t => t.Type == TransferTaskType.Move);
        var clearanceTask = Assert.Single(await ctx.Tasks.ListChildrenAsync(parentTask.Id));

        // 清障在途期间父任务先失败
        await callback.OnTaskFailedAsync(parentTask.Id, "PARENT_ABORTED");
        Assert.Equal(TransferTaskStatus.Failed, parentTask.Status);

        // 在途清障任务随后完成回调：不得因父任务已 Failed 而抛 DomainException
        await callback.OnTaskCompletedAsync(clearanceTask.Id);

        Assert.Equal(TransferTaskStatus.Completed, clearanceTask.Status);
        Assert.Equal(TransferTaskStatus.Failed, parentTask.Status);
        Assert.Equal(ContainerStatus.Staged, c21.Status);
        Assert.Equal(LocationStatus.Free, loc21.Status);
        Assert.Contains(
            await ctx.Transactions.ListByContainerAsync(c21.Id),
            t => t.Type == InventoryTransactionType.Clearance);
    }

    [Fact]
    public async Task OnTaskCompletedAsync_MultiLineInbound_CompletesOrderEvenIfFirstLineLocationAlreadyReleased()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync();
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var item = new Item("SKU-REL", "部分出库后再入库完成测试物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (_, _, callback) = CreateServices(ctx);

        var inOrder = new InboundOrder("IN-PARTIAL-PICK-01");
        var line1 = inOrder.AddLine(item.Id, 10);
        var line2 = inOrder.AddLine(item.Id, 10);
        line1.AssignTarget(loc21.Id);
        line2.AssignTarget(loc22.Id);
        loc21.Lock();
        loc22.Lock();
        inOrder.StartReceiving();
        await ctx.InboundOrders.AddAsync(inOrder);

        var inTask1 = new TransferTask("TSK-IN-P1", TransferTaskType.Inbound, 50, "CONVEYOR-01", loc21.Code, inOrder.OrderNo);
        var inTask2 = new TransferTask("TSK-IN-P2", TransferTaskType.Inbound, 50, "CONVEYOR-01", loc22.Code, inOrder.OrderNo);
        await ctx.Tasks.AddAsync(inTask1);
        await ctx.Tasks.AddAsync(inTask2);
        await ctx.Db.SaveChangesAsync();

        await callback.OnTaskCompletedAsync(inTask1.Id);
        Assert.Equal(InboundOrderStatus.Receiving, inOrder.Status);

        // 模拟第 1 行容器在第 2 行入库完成前已被拣选出库导致 loc21 重新变为 Free
        var c1 = (await ctx.Containers.GetByLocationAsync(loc21.Id))!;
        c1.Ship();
        loc21.Release();
        await ctx.Db.SaveChangesAsync();

        await callback.OnTaskCompletedAsync(inTask2.Id);
        Assert.Equal(InboundOrderStatus.Completed, inOrder.Status);
    }

    private sealed class RecordingMonitorNotifier : IWcsMonitorNotifier
    {
        public List<RelocationCreatedEvent> RelocationEvents { get; } = [];

        public Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default)
        {
            RelocationEvents.Add(payload);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ScheduleClearanceAndRestore_EmitsRelocationCreatedNotifications()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var (item, _) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var (_, c22) = await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);

        var notifier = new RecordingMonitorNotifier();
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var relocation = new RelocationService(
            ctx.MoveOrders, ctx.Containers, ctx.Locations, ctx.Layouts,
            ctx.Tasks, ctx.TaskEvents, ctx.OperationLogs, reachability, ctx.UnitOfWork, notifier);
        var callback = new WmsTaskCompletionCallback(
            ctx.Tasks, ctx.InboundOrders, ctx.OutboundOrders, ctx.MoveOrders,
            ctx.Containers, ctx.Locations, ctx.Transactions, ctx.TaskEvents,
            ctx.OperationLogs, relocation, ctx.UnitOfWork);

        await relocation.CreateAndStartAsync(c22.Id, loc23.Id, "operator-n");
        Assert.Contains(notifier.RelocationEvents, e => e.TaskType == TransferTaskType.Clearance);

        var parentTask = (await ctx.Tasks.ListAllAsync()).Single(t => t.Type == TransferTaskType.Move);
        var clrTask = Assert.Single(await ctx.Tasks.ListChildrenAsync(parentTask.Id));
        await callback.OnTaskCompletedAsync(clrTask.Id);
        await callback.OnTaskCompletedAsync(parentTask.Id);

        Assert.Contains(notifier.RelocationEvents, e => e.TaskType == TransferTaskType.Restore);
        Assert.All(notifier.RelocationEvents, e => Assert.Equal(parentTask.TaskNo, e.ParentTaskNo));
    }

    [Fact]
    public async Task ScheduleClearanceAsync_PublishesRelocationCreatedEventWithParentTaskNo()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var notifier = new RecordingMonitorNotifier();
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var service = new RelocationService(
            ctx.MoveOrders,
            ctx.Containers,
            ctx.Locations,
            ctx.Layouts,
            ctx.Tasks,
            ctx.TaskEvents,
            ctx.OperationLogs,
            reachability,
            ctx.UnitOfWork,
            notifier);

        var item = new Item("SKU-EVT", "事件测试物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc2 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var buf = Assert.Single(await ctx.Layouts.ListBufferPositionsAsync(versionId));
        loc1.Occupy();
        loc2.Occupy();
        var blocking = new Container("PAL-BLK-EVT", item.Id, 5, loc1.Id);
        await ctx.Containers.AddAsync(blocking);
        var parentTask = new TransferTask("TSK-PARENT-EVT", TransferTaskType.Outbound, 50, loc2.Code, "CONVEYOR-01", "OUT-EVT");
        await ctx.Tasks.AddAsync(parentTask);
        await ctx.Db.SaveChangesAsync();

        await service.ScheduleClearanceAsync(
            parentTask,
            [new ClearanceStepPlan(blocking.Id, loc1.Id, buf.Id, loc1.Layer)],
            "op1");

        var ev = Assert.Single(notifier.RelocationEvents);
        Assert.Equal(parentTask.Id, ev.ParentTaskId);
        Assert.Equal("TSK-PARENT-EVT", ev.ParentTaskNo);
    }

    [Fact]
    public async Task TwoBuffersRestoreSequentially_UpdatesOnlyMatchingContainerStagingBufferId()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 2);
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var loc24 = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;

        var (_, cOuter) = await SeedOccupiedAsync(ctx, loc22, "CTN-OUTER");
        var (_, cInner) = await SeedOccupiedAsync(ctx, loc23, "CTN-INNER");
        var (_, cTarget) = await SeedOccupiedAsync(ctx, loc24, "CTN-TARGET");

        var (reachability, relocation, callback) = CreateServices(ctx);
        var plan = await reachability.PlanForInboundOrOutboundAsync(loc24);
        Assert.Equal(2, plan.ClearanceSteps.Count);

        var parentTask = new TransferTask("TSK-PAR-BUF", TransferTaskType.Outbound, 60, loc24.Code, "CONVEYOR-01", "OUT-BUF");
        await ctx.Tasks.AddAsync(parentTask);
        await ctx.Db.SaveChangesAsync();

        await relocation.ScheduleClearanceAsync(parentTask, plan.ClearanceSteps, "tester");
        await ctx.Db.SaveChangesAsync();

        var clearances = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Where(t => t.Type == TransferTaskType.Clearance)
            .OrderBy(t => t.Id)
            .ToList();
        Assert.Equal(2, clearances.Count);
        Assert.True(clearances[0].Id < clearances[1].Id);
        Assert.Equal(loc22.Code, clearances[0].SourceCode);
        Assert.Equal(loc23.Code, clearances[1].SourceCode);

        // 由外到里依次完成清障
        await callback.OnTaskCompletedAsync(clearances[0].Id);
        await callback.OnTaskCompletedAsync(clearances[1].Id);

        var outerBufId = cOuter.StagingBufferId!.Value;
        var innerBufId = cInner.StagingBufferId!.Value;
        Assert.NotEqual(outerBufId, innerBufId);

        // 模拟父任务完成后触发恢复
        parentTask.Start();
        parentTask.Complete();
        await ctx.Db.SaveChangesAsync();
        await relocation.TryTriggerRestoreAsync(parentTask);
        await ctx.Db.SaveChangesAsync();

        var restores = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Where(t => t.Type == TransferTaskType.Restore)
            .OrderBy(t => t.Id)
            .ToList();
        Assert.Equal(2, restores.Count);
        Assert.True(restores[0].Id < restores[1].Id);
        Assert.Equal(loc23.Code, restores[0].TargetCode);
        Assert.Equal(loc22.Code, restores[1].TargetCode);

        // 先恢复里层（innerBufId -> loc23）：仅 cInner 回到 InStock，cOuter 仍保持 Staged 在 outerBufId
        await callback.OnTaskCompletedAsync(restores[0].Id);
        Assert.Equal(ContainerStatus.InStock, cInner.Status);
        Assert.Null(cInner.StagingBufferId);
        Assert.Equal(loc23.Id, cInner.LocationId);
        Assert.Equal(ContainerStatus.Staged, cOuter.Status);
        Assert.Equal(outerBufId, cOuter.StagingBufferId);

        // 再恢复外层（outerBufId -> loc22）：cOuter 回到 InStock
        await callback.OnTaskCompletedAsync(restores[1].Id);
        Assert.Equal(ContainerStatus.InStock, cOuter.Status);
        Assert.Null(cOuter.StagingBufferId);
        Assert.Equal(loc22.Id, cOuter.LocationId);
    }
}

