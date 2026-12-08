using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Infrastructure;
using WcsDemo.Wms.Services;
using WcsDemo.Wms.Tests.TestDoubles;

namespace WcsDemo.Wms.Tests;

public sealed class InboundOutboundServiceTests
{
    private static (InboundService inbound, OutboundService outbound, WmsTaskCompletionCallback callback) BuildServices(
        InMemoryWmsTestContext ctx)
    {
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);
        var locationService = new LocationService(
            ctx.Locations, strategy, ctx.Containers, ctx.Items, ctx.Transactions, ctx.Tasks, ctx.OperationLogs, ctx.UnitOfWork);
        var relocation = new RelocationService(
            ctx.MoveOrders, ctx.Containers, ctx.Locations, ctx.Layouts, ctx.Tasks,
            ctx.TaskEvents, ctx.OperationLogs, reachability, ctx.UnitOfWork);
        var callback = new WmsTaskCompletionCallback(
            ctx.Tasks, ctx.InboundOrders, ctx.OutboundOrders, ctx.MoveOrders,
            ctx.Containers, ctx.Locations, ctx.Transactions,
            ctx.TaskEvents, ctx.OperationLogs, relocation, ctx.UnitOfWork);
        var conveyorStrategy = new DefaultConveyorAllocationStrategy(ctx.Layouts, ctx.Tasks);
        var outboundAllocationStrategy = new FifoOutboundAllocationStrategy();
        var inbound = new InboundService(
            ctx.InboundOrders, ctx.Items, ctx.Layouts, ctx.Tasks,
            locationService, reachability, relocation, ctx.OperationLogs, ctx.UnitOfWork);
        var outbound = new OutboundService(
            ctx.OutboundOrders, ctx.Items, ctx.Containers, ctx.Locations,
            ctx.Tasks, outboundAllocationStrategy, conveyorStrategy, reachability, relocation, ctx.OperationLogs, ctx.UnitOfWork);

        return (inbound, outbound, callback);
    }

    [Fact]
    public async Task Inbound_CreateReceiveAndComplete_CreatesContainerAndCompletesOrder()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-IN", "标准料箱");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (inbound, _, callback) = BuildServices(ctx);

        var order = await inbound.CreateAsync(null, [new OrderLineInput(item.Id, 10)], operatorName: "admin");
        Assert.Equal(InboundOrderStatus.Created, order.Status);
        Assert.Equal("CONVEYOR-01", order.SourceConveyorId);

        var receiving = await inbound.ReceiveAsync(order.OrderNo, "admin");
        Assert.Equal(InboundOrderStatus.Receiving, receiving.Status);
        var assignedLocId = receiving.Lines.Single().TargetLocationId!.Value;
        var loc = await ctx.Locations.GetByIdAsync(assignedLocId);
        Assert.Equal(LocationStatus.Locked, loc!.Status);

        var task = (await ctx.Tasks.ListQueuedAsync()).Single();
        Assert.Equal(TransferTaskType.Inbound, task.Type);
        Assert.Equal("CONVEYOR-01", task.SourceCode);
        Assert.Equal(loc.Code, task.TargetCode);

        task.Start();
        task.Complete();
        await ctx.Db.SaveChangesAsync();

        await callback.OnTaskCompletedAsync(task.Id);

        var updatedOrder = await inbound.GetByNoAsync(order.OrderNo);
        Assert.Equal(InboundOrderStatus.Completed, updatedOrder!.Status);
        Assert.Equal(LocationStatus.Occupied, (await ctx.Locations.GetByIdAsync(assignedLocId))!.Status);
        var createdContainer = Assert.Single(await ctx.Containers.ListByItemAsync(item.Id));
        var createdTx = Assert.Single(await ctx.Transactions.ListRecentAsync(10));
        Assert.Equal(createdContainer.InboundAt, createdTx.OccurredAt);
        Assert.Equal(Container.FormatBatchNo(createdContainer.InboundAt), createdContainer.BatchNo);
    }

    [Fact]
    public async Task Inbound_MultiLine_AllocatesDistinctLocations_AndIsAtomicOnInsufficientLocations()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-IN-MULTI", "多行入库物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (inbound, _, _) = BuildServices(ctx);

        // 先占满除 1 个库位外的所有库位，验证两行入库原子性回滚
        var allLocations = await ctx.Locations.ListAllAsync();
        foreach (var loc in allLocations.Skip(1))
            loc.Disable();
        await ctx.Db.SaveChangesAsync();

        var insufficientOrder = await inbound.CreateAsync(
            null,
            [new OrderLineInput(item.Id, 5), new OrderLineInput(item.Id, 8)],
            operatorName: "admin");

        await Assert.ThrowsAsync<DomainException>(() => inbound.ReceiveAsync(insufficientOrder.OrderNo, "admin"));
        Assert.Equal(InboundOrderStatus.Created, (await inbound.GetByNoAsync(insufficientOrder.OrderNo))!.Status);
        Assert.Equal(LocationStatus.Free, allLocations[0].Status);
        Assert.All(insufficientOrder.Lines, l => Assert.Null(l.TargetLocationId));
        Assert.Empty(await ctx.Tasks.ListAllAsync());

        // 恢复一个库位后，两行入库应分配到互不相同的目标库位
        allLocations[1].Enable();
        await ctx.Db.SaveChangesAsync();

        var received = await inbound.ReceiveAsync(insufficientOrder.OrderNo, "admin");
        Assert.Equal(InboundOrderStatus.Receiving, received.Status);
        var assignedIds = received.Lines.Select(l => l.TargetLocationId!.Value).ToList();
        Assert.Equal(2, assignedIds.Distinct().Count());
    }

    [Fact]
    public async Task Inbound_CancelAsync_HandlesCreatedQueuedExecutingAndCompletedStates()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-IN-CANCEL", "取消测试物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (inbound, _, _) = BuildServices(ctx);

        // Created 直接取消
        var createdOrder = await inbound.CreateAsync(null, [new OrderLineInput(item.Id, 10)], operatorName: "admin");
        var cancelledCreated = await inbound.CancelAsync(createdOrder.OrderNo, "admin");
        Assert.Equal(InboundOrderStatus.Cancelled, cancelledCreated.Status);

        // Receiving 且任务处于 Queued：释放锁位，任务标失败 ORDER_CANCELLED
        var queuedOrder = await inbound.CreateAsync(null, [new OrderLineInput(item.Id, 10)], operatorName: "admin");
        await inbound.ReceiveAsync(queuedOrder.OrderNo, "admin");
        var lockedLocId = queuedOrder.Lines.Single().TargetLocationId!.Value;

        var cancelledReceiving = await inbound.CancelAsync(queuedOrder.OrderNo, "admin");
        Assert.Equal(InboundOrderStatus.Cancelled, cancelledReceiving.Status);
        Assert.Equal(LocationStatus.Free, (await ctx.Locations.GetByIdAsync(lockedLocId))!.Status);

        var failedTask = (await ctx.Tasks.ListAllAsync(type: TransferTaskType.Inbound))
            .Single(t => t.OrderNo == queuedOrder.OrderNo);
        Assert.Equal(TransferTaskStatus.Failed, failedTask.Status);
        Assert.Equal("ORDER_CANCELLED", failedTask.ErrorCode);

        // Receiving 且任务已开始执行：拒绝取消
        var executingOrder = await inbound.CreateAsync(null, [new OrderLineInput(item.Id, 10)], operatorName: "admin");
        await inbound.ReceiveAsync(executingOrder.OrderNo, "admin");
        var execTask = (await ctx.Tasks.ListQueuedAsync()).Single(t => t.OrderNo == executingOrder.OrderNo);
        execTask.Start();
        await ctx.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => inbound.CancelAsync(executingOrder.OrderNo, "admin"));
        Assert.Equal(InboundOrderStatus.Receiving, (await inbound.GetByNoAsync(executingOrder.OrderNo))!.Status);
    }

    [Fact]
    public async Task Outbound_ExactPalletMatch_AllocatePickCompleteAndCancelReleasesReservation()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-OUT", "整托物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc = await ctx.Locations.GetByCodeAsync("R2-C01-L01");
        loc!.Occupy();
        var container = new Container("PAL-OUT-01", item.Id, 25, loc.Id);
        await ctx.Containers.AddAsync(container);
        await ctx.Db.SaveChangesAsync();

        var (_, outbound, callback) = BuildServices(ctx);

        // 非整托数量（20 != 25）应拒绝分配
        var mismatchOrder = await outbound.CreateAsync(null, [new OrderLineInput(item.Id, 20)], "admin");
        await Assert.ThrowsAsync<DomainException>(() => outbound.AllocateAsync(mismatchOrder.OrderNo, "admin"));

        // 取消后验证整托分配与取消释放预留
        await outbound.CancelAsync(mismatchOrder.OrderNo, "admin");

        var order1 = await outbound.CreateAsync(null, [new OrderLineInput(item.Id, 25)], "admin");
        await outbound.AllocateAsync(order1.OrderNo, "admin");
        Assert.Equal(LocationStatus.Reserved, (await ctx.Locations.GetByIdAsync(loc.Id))!.Status);

        await outbound.CancelAsync(order1.OrderNo, "admin");
        Assert.Equal(LocationStatus.Occupied, (await ctx.Locations.GetByIdAsync(loc.Id))!.Status);

        var order2 = await outbound.CreateAsync(null, [new OrderLineInput(item.Id, 25)], "admin");
        await outbound.AllocateAsync(order2.OrderNo, "admin");
        await outbound.StartPickingAsync(order2.OrderNo, "admin");

        // 拣货中不允许取消
        await Assert.ThrowsAsync<DomainException>(() => outbound.CancelAsync(order2.OrderNo, "admin"));

        var task = (await ctx.Tasks.ListQueuedAsync()).Single();
        Assert.Equal(TransferTaskType.Outbound, task.Type);
        Assert.Equal(loc.Code, task.SourceCode);
        Assert.Equal("CONVEYOR-01", task.TargetCode);

        task.Start();
        task.Complete();
        await ctx.Db.SaveChangesAsync();

        await callback.OnTaskCompletedAsync(task.Id);

        var completed = await outbound.GetByNoAsync(order2.OrderNo);
        Assert.Equal(OutboundOrderStatus.Completed, completed!.Status);
        Assert.Equal(ContainerStatus.Outbound, (await ctx.Containers.GetByIdAsync(container.Id))!.Status);
        Assert.Equal(LocationStatus.Free, (await ctx.Locations.GetByIdAsync(loc.Id))!.Status);
    }

    [Fact]
    public async Task Outbound_AllocateAsync_OrdersDeterministicallyByLayerRowColumn_AndRejectsPartialAllocation()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-SORT", "排序物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var locLayer2 = await ctx.Locations.GetByCodeAsync("R2-C01-L02");
        var locLayer1Col3 = await ctx.Locations.GetByCodeAsync("R2-C03-L01");
        locLayer2!.Occupy();
        locLayer1Col3!.Occupy();

        // 故意先插入 Layer2，再插入 Layer1，且入库时间一致，验证同时间下按 Layer/Row/Column 升序选择 Layer1
        var sameInboundAt = new DateTime(2026, 12, 8, 8, 0, 0, DateTimeKind.Utc);
        var cLayer2 = new Container("PAL-L2", item.Id, 15, locLayer2.Id, sameInboundAt);
        var cLayer1 = new Container("PAL-L1", item.Id, 15, locLayer1Col3.Id, sameInboundAt);
        await ctx.Containers.AddAsync(cLayer2);
        await ctx.Containers.AddAsync(cLayer1);
        await ctx.Db.SaveChangesAsync();

        var (_, outbound, _) = BuildServices(ctx);

        // 需要 3 托但只有 2 托：整单回滚不预留任何库位
        var tooManyOrder = await outbound.CreateAsync(
            null,
            [new OrderLineInput(item.Id, 15), new OrderLineInput(item.Id, 15), new OrderLineInput(item.Id, 15)],
            "admin");
        await Assert.ThrowsAsync<DomainException>(() => outbound.AllocateAsync(tooManyOrder.OrderNo, "admin"));
        Assert.Equal(OutboundOrderStatus.Created, (await outbound.GetByNoAsync(tooManyOrder.OrderNo))!.Status);
        Assert.Equal(LocationStatus.Occupied, (await ctx.Locations.GetByIdAsync(locLayer1Col3.Id))!.Status);
        Assert.Equal(LocationStatus.Occupied, (await ctx.Locations.GetByIdAsync(locLayer2.Id))!.Status);

        // 1 托应优先命中 L01-R2-C03
        var singleOrder = await outbound.CreateAsync(null, [new OrderLineInput(item.Id, 15)], "admin");
        var allocated = await outbound.AllocateAsync(singleOrder.OrderNo, "admin");
        Assert.Equal(cLayer1.Id, allocated.Lines.Single().ContainerId);
        Assert.Equal(locLayer1Col3.Id, allocated.Lines.Single().SourceLocationId);
    }

    [Fact]
    public async Task InboundAndOutbound_UseCustomConveyorCodeFromLayout()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync();

        // 修改输送线编号为自定义值，验证布局首个 Conveyor 生效
        var existingConveyor = ctx.Db.DeviceInstances.Single(d => d.LayoutVersionId == versionId && d.Kind == DeviceKind.Conveyor);
        ctx.Db.DeviceInstances.Remove(existingConveyor);
        await ctx.Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(versionId, "CV-CUSTOM-02", DeviceKind.Conveyor, 5200, 1, 1, 1),
        ]);

        var item = new Item("SKU-CV", "自定义输送线物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (inbound, outbound, callback) = BuildServices(ctx);

        var inOrder = await inbound.CreateAsync("IN-CUSTOM-01", [new OrderLineInput(item.Id, 12)], operatorName: "admin");
        await inbound.ReceiveAsync(inOrder.OrderNo, "admin");
        var inTask = (await ctx.Tasks.ListQueuedAsync()).Single(t => t.Type == TransferTaskType.Inbound);
        Assert.Equal("CV-CUSTOM-02", inTask.SourceCode);

        inTask.Start();
        inTask.Complete();
        await ctx.Db.SaveChangesAsync();
        await callback.OnTaskCompletedAsync(inTask.Id);

        var outOrder = await outbound.CreateAsync("OUT-CUSTOM-01", [new OrderLineInput(item.Id, 12)], "admin");
        await outbound.AllocateAsync(outOrder.OrderNo, "admin");
        await outbound.StartPickingAsync(outOrder.OrderNo, "admin");
        var outTask = (await ctx.Tasks.ListQueuedAsync()).Single(t => t.Type == TransferTaskType.Outbound);
        Assert.Equal("CV-CUSTOM-02", outTask.TargetCode);
    }

    [Fact]
    public async Task AddWcsWms_ResolvesAllRegisteredServicesCleanly()
    {
        var services = new ServiceCollection();
        services.AddWcsInfrastructure("server=localhost;port=3306;database=wcs_di_check;user=wcs;password=wcs");
        services.AddWcsWms();

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });

        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;

        Assert.NotNull(sp.GetRequiredService<IReachabilityService>());
        Assert.NotNull(sp.GetRequiredService<ILayoutService>());
        Assert.NotNull(sp.GetRequiredService<ISettingsService>());
        Assert.NotNull(sp.GetRequiredService<IItemService>());
        Assert.NotNull(sp.GetRequiredService<ILocationAllocationStrategy>());
        Assert.NotNull(sp.GetRequiredService<IOutboundAllocationStrategy>());
        Assert.NotNull(sp.GetRequiredService<IConveyorAllocationStrategy>());
        Assert.NotNull(sp.GetRequiredService<ILocationService>());
        Assert.NotNull(sp.GetRequiredService<IInventoryService>());
        Assert.NotNull(sp.GetRequiredService<IRelocationService>());
        Assert.NotNull(sp.GetRequiredService<IInboundService>());
        Assert.NotNull(sp.GetRequiredService<IOutboundService>());
        Assert.NotNull(sp.GetRequiredService<ITaskCompletionCallback>());
    }

    [Fact]
    public async Task Outbound_StartPickingWithBlocker_SchedulesClearanceAndCompletesFlow()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);

        var itemBlocker = new Item("SKU-BLK", "阻挡物料");
        var itemTarget = new Item("SKU-TGT", "目标出库物料");
        await ctx.Items.AddAsync(itemBlocker);
        await ctx.Items.AddAsync(itemTarget);
        await ctx.Db.SaveChangesAsync();

        var blockerLoc = await ctx.Locations.GetByCodeAsync("R2-C01-L01");
        var targetLoc = await ctx.Locations.GetByCodeAsync("R2-C02-L01");
        blockerLoc!.Occupy();
        targetLoc!.Occupy();
        await ctx.Containers.AddAsync(new Container("PAL-BLK", itemBlocker.Id, 10, blockerLoc.Id));
        await ctx.Containers.AddAsync(new Container("PAL-TGT", itemTarget.Id, 20, targetLoc.Id));
        await ctx.Db.SaveChangesAsync();

        var (_, outbound, callback) = BuildServices(ctx);

        var order = await outbound.CreateAsync(null, [new OrderLineInput(itemTarget.Id, 20)], "admin");
        await outbound.AllocateAsync(order.OrderNo, "admin");
        await outbound.StartPickingAsync(order.OrderNo, "admin");

        var allQueued = await ctx.Tasks.ListQueuedAsync();
        var outboundTask = allQueued.Single(t => t.Type == TransferTaskType.Outbound);
        var clearanceTask = allQueued.Single(t => t.Type == TransferTaskType.Clearance);
        Assert.True(outboundTask.WaitingForClearance);
        Assert.Equal(outboundTask.Id, clearanceTask.ParentTaskId);

        // 先完成清障任务，父出库任务应解除清障等待
        clearanceTask.Start();
        clearanceTask.Complete();
        await ctx.Db.SaveChangesAsync();
        await callback.OnTaskCompletedAsync(clearanceTask.Id);

        var refreshedOutboundTask = await ctx.Tasks.GetByIdAsync(outboundTask.Id);
        Assert.False(refreshedOutboundTask!.WaitingForClearance);

        // 再完成出库任务，单据完成并自动触发原阻挡容器恢复
        refreshedOutboundTask.Start();
        refreshedOutboundTask.Complete();
        await ctx.Db.SaveChangesAsync();
        await callback.OnTaskCompletedAsync(refreshedOutboundTask.Id);

        var completedOrder = await outbound.GetByNoAsync(order.OrderNo);
        Assert.Equal(OutboundOrderStatus.Completed, completedOrder!.Status);
        var restoreTask = (await ctx.Tasks.ListQueuedAsync()).Single(t => t.Type == TransferTaskType.Restore);
        Assert.Equal(outboundTask.Id, restoreTask.ParentTaskId);
    }

    [Fact]
    public async Task CreateAndList_ValidateInputsAndFilterByStatus()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-VAL", "校验物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (inbound, outbound, _) = BuildServices(ctx);

        await Assert.ThrowsAsync<DomainException>(() => inbound.CreateAsync(null, [], operatorName: "admin"));
        await Assert.ThrowsAsync<DomainException>(() => outbound.CreateAsync(null, [], "admin"));
        await Assert.ThrowsAsync<DomainException>(() => inbound.CreateAsync(null, [null!], operatorName: "admin"));
        await Assert.ThrowsAsync<DomainException>(() => outbound.CreateAsync(null, [null!], "admin"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => inbound.CreateAsync(null, [new OrderLineInput(9999, 1)], operatorName: "admin"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => outbound.CreateAsync(null, [new OrderLineInput(9999, 1)], "admin"));

        await inbound.CreateAsync("IN-DUP-01", [new OrderLineInput(item.Id, 5)], operatorName: "admin");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            inbound.CreateAsync("IN-DUP-01", [new OrderLineInput(item.Id, 5)], operatorName: "admin"));

        await outbound.CreateAsync("OUT-DUP-01", [new OrderLineInput(item.Id, 5)], "admin");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            outbound.CreateAsync("OUT-DUP-01", [new OrderLineInput(item.Id, 5)], "admin"));

        await inbound.CancelAsync("IN-DUP-01", "admin");
        await outbound.CancelAsync("OUT-DUP-01", "admin");

        Assert.Single(await inbound.ListAsync(InboundOrderStatus.Cancelled));
        Assert.Empty(await inbound.ListAsync(InboundOrderStatus.Created));
        Assert.Single(await outbound.ListAsync(OutboundOrderStatus.Cancelled));
        Assert.Empty(await outbound.ListAsync(OutboundOrderStatus.Created));
    }

    [Fact]
    public async Task Inbound_CancelAsync_RejectsClearanceChildrenAndCompletedOrder()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);

        var blockerItem = new Item("SKU-BLK-IN", "阻挡物料");
        var inboundItem = new Item("SKU-IN-CLR", "入库清障物料");
        await ctx.Items.AddAsync(blockerItem);
        await ctx.Items.AddAsync(inboundItem);
        await ctx.Db.SaveChangesAsync();

        var blockerLoc = await ctx.Locations.GetByCodeAsync("R2-C01-L01");
        blockerLoc!.Occupy();
        await ctx.Containers.AddAsync(new Container("PAL-BLK-IN", blockerItem.Id, 10, blockerLoc.Id));
        await ctx.Db.SaveChangesAsync();

        var (inbound, _, callback) = BuildServices(ctx);

        var order = await inbound.CreateAsync(null, [new OrderLineInput(inboundItem.Id, 15)], operatorName: "admin");
        await inbound.ReceiveAsync(order.OrderNo, "admin");

        var inboundTask = (await ctx.Tasks.ListByOrderNoAsync(order.OrderNo)).Single();
        var clearanceTask = (await ctx.Tasks.ListChildrenAsync(inboundTask.Id)).Single();

        // 完成清障后，父入库任务仍处于 Queued（WaitingForClearance == false），但已有暂存子任务，仍禁止取消
        clearanceTask.Start();
        clearanceTask.Complete();
        await ctx.Db.SaveChangesAsync();
        await callback.OnTaskCompletedAsync(clearanceTask.Id);

        var refreshedInboundTask = await ctx.Tasks.GetByIdAsync(inboundTask.Id);
        Assert.Equal(TransferTaskStatus.Queued, refreshedInboundTask!.Status);
        Assert.False(refreshedInboundTask.WaitingForClearance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => inbound.CancelAsync(order.OrderNo, "admin"));
        Assert.Equal(InboundOrderStatus.Receiving, (await inbound.GetByNoAsync(order.OrderNo))!.Status);

        // 完成入库后，Completed 状态取消应抛 DomainException
        refreshedInboundTask.Start();
        refreshedInboundTask.Complete();
        await ctx.Db.SaveChangesAsync();
        await callback.OnTaskCompletedAsync(refreshedInboundTask.Id);

        Assert.Equal(InboundOrderStatus.Completed, (await inbound.GetByNoAsync(order.OrderNo))!.Status);
        await Assert.ThrowsAsync<DomainException>(() => inbound.CancelAsync(order.OrderNo, "admin"));
    }

    [Fact]
    public async Task Inbound_ReceiveAsync_BatchPrePlanning_TracksBufferCapacityAcrossLines()
    {
        // 场景 1：仅 1 个容量为 1 的缓冲位，两行都需要清障 -> 整单原子拒绝，不锁定任何库位
        await using (var ctxInsufficient = new InMemoryWmsTestContext())
        {
            await SeedDualBranchLayoutAsync(ctxInsufficient, buffersCount: 1, bufferCapacity: 1);
            var blockerItem = new Item("SKU-BLK-1", "阻挡物料");
            var inboundItem = new Item("SKU-IN-1", "入库物料");
            await ctxInsufficient.Items.AddAsync(blockerItem);
            await ctxInsufficient.Items.AddAsync(inboundItem);
            await ctxInsufficient.Db.SaveChangesAsync();

            var b1 = await ctxInsufficient.Locations.GetByCodeAsync("R2-C01-L01");
            var b2 = await ctxInsufficient.Locations.GetByCodeAsync("R2-C04-L01");
            b1!.Occupy();
            b2!.Occupy();
            await ctxInsufficient.Containers.AddAsync(new Container("PAL-B1", blockerItem.Id, 5, b1.Id));
            await ctxInsufficient.Containers.AddAsync(new Container("PAL-B2", blockerItem.Id, 5, b2.Id));
            await ctxInsufficient.Db.SaveChangesAsync();

            var (inbound, _, _) = BuildServices(ctxInsufficient);
            var order = await inbound.CreateAsync(
                null,
                [new OrderLineInput(inboundItem.Id, 10), new OrderLineInput(inboundItem.Id, 12)],
                operatorName: "admin");

            await Assert.ThrowsAsync<DomainException>(() => inbound.ReceiveAsync(order.OrderNo, "admin"));
            Assert.Equal(InboundOrderStatus.Created, (await inbound.GetByNoAsync(order.OrderNo))!.Status);
            Assert.Equal(LocationStatus.Free, (await ctxInsufficient.Locations.GetByCodeAsync("R2-C02-L01"))!.Status);
            Assert.Equal(LocationStatus.Free, (await ctxInsufficient.Locations.GetByCodeAsync("R2-C03-L01"))!.Status);
            Assert.Empty(await ctxInsufficient.Tasks.ListAllAsync());
        }

        // 场景 2：2 个容量为 1 的缓冲位，两行各自占用不同缓冲位，无双分冲突
        await using (var ctxSufficient = new InMemoryWmsTestContext())
        {
            await SeedDualBranchLayoutAsync(ctxSufficient, buffersCount: 2, bufferCapacity: 1);
            var blockerItem = new Item("SKU-BLK-2", "阻挡物料");
            var inboundItem = new Item("SKU-IN-2", "入库物料");
            await ctxSufficient.Items.AddAsync(blockerItem);
            await ctxSufficient.Items.AddAsync(inboundItem);
            await ctxSufficient.Db.SaveChangesAsync();

            var b1 = await ctxSufficient.Locations.GetByCodeAsync("R2-C01-L01");
            var b2 = await ctxSufficient.Locations.GetByCodeAsync("R2-C04-L01");
            b1!.Occupy();
            b2!.Occupy();
            await ctxSufficient.Containers.AddAsync(new Container("PAL-B1", blockerItem.Id, 5, b1.Id));
            await ctxSufficient.Containers.AddAsync(new Container("PAL-B2", blockerItem.Id, 5, b2.Id));
            await ctxSufficient.Db.SaveChangesAsync();

            var (inbound, _, _) = BuildServices(ctxSufficient);
            var order = await inbound.CreateAsync(
                null,
                [new OrderLineInput(inboundItem.Id, 10), new OrderLineInput(inboundItem.Id, 12)],
                operatorName: "admin");

            var receiving = await inbound.ReceiveAsync(order.OrderNo, "admin");
            Assert.Equal(InboundOrderStatus.Receiving, receiving.Status);

            var clearanceTasks = (await ctxSufficient.Tasks.ListAllAsync(type: TransferTaskType.Clearance)).ToList();
            Assert.Equal(2, clearanceTasks.Count);
            Assert.Equal(2, clearanceTasks.Select(t => t.TargetCode).Distinct().Count());
        }
    }

    [Fact]
    public async Task Outbound_StartPickingAsync_BatchPrePlanning_TracksBufferCapacityAcrossLines()
    {
        // 场景 1：仅 1 个容量为 1 的缓冲位，两行出库均被阻挡 -> 整单原子拒绝，状态保持 Allocated
        await using (var ctxInsufficient = new InMemoryWmsTestContext())
        {
            await SeedDualBranchLayoutAsync(ctxInsufficient, buffersCount: 1, bufferCapacity: 1);
            var blockerItem = new Item("SKU-BLK-OUT1", "阻挡物料");
            var outItem = new Item("SKU-OUT-1", "出库物料");
            await ctxInsufficient.Items.AddAsync(blockerItem);
            await ctxInsufficient.Items.AddAsync(outItem);
            await ctxInsufficient.Db.SaveChangesAsync();

            var b1 = await ctxInsufficient.Locations.GetByCodeAsync("R2-C01-L01");
            var b2 = await ctxInsufficient.Locations.GetByCodeAsync("R2-C04-L01");
            var t1 = await ctxInsufficient.Locations.GetByCodeAsync("R2-C02-L01");
            var t2 = await ctxInsufficient.Locations.GetByCodeAsync("R2-C03-L01");
            b1!.Occupy();
            b2!.Occupy();
            t1!.Occupy();
            t2!.Occupy();
            await ctxInsufficient.Containers.AddAsync(new Container("PAL-B1", blockerItem.Id, 5, b1.Id));
            await ctxInsufficient.Containers.AddAsync(new Container("PAL-B2", blockerItem.Id, 5, b2.Id));
            await ctxInsufficient.Containers.AddAsync(new Container("PAL-T1", outItem.Id, 20, t1.Id));
            await ctxInsufficient.Containers.AddAsync(new Container("PAL-T2", outItem.Id, 20, t2.Id));
            await ctxInsufficient.Db.SaveChangesAsync();

            var (_, outbound, _) = BuildServices(ctxInsufficient);
            var order = await outbound.CreateAsync(
                null,
                [new OrderLineInput(outItem.Id, 20), new OrderLineInput(outItem.Id, 20)],
                "admin");
            await outbound.AllocateAsync(order.OrderNo, "admin");

            await Assert.ThrowsAsync<DomainException>(() => outbound.StartPickingAsync(order.OrderNo, "admin"));
            Assert.Equal(OutboundOrderStatus.Allocated, (await outbound.GetByNoAsync(order.OrderNo))!.Status);
            Assert.Empty(await ctxInsufficient.Tasks.ListAllAsync());
        }

        // 场景 2：2 个容量为 1 的缓冲位，两行出库均成功且分配到不同缓冲位
        await using (var ctxSufficient = new InMemoryWmsTestContext())
        {
            await SeedDualBranchLayoutAsync(ctxSufficient, buffersCount: 2, bufferCapacity: 1);
            var blockerItem = new Item("SKU-BLK-OUT2", "阻挡物料");
            var outItem = new Item("SKU-OUT-2", "出库物料");
            await ctxSufficient.Items.AddAsync(blockerItem);
            await ctxSufficient.Items.AddAsync(outItem);
            await ctxSufficient.Db.SaveChangesAsync();

            var b1 = await ctxSufficient.Locations.GetByCodeAsync("R2-C01-L01");
            var b2 = await ctxSufficient.Locations.GetByCodeAsync("R2-C04-L01");
            var t1 = await ctxSufficient.Locations.GetByCodeAsync("R2-C02-L01");
            var t2 = await ctxSufficient.Locations.GetByCodeAsync("R2-C03-L01");
            b1!.Occupy();
            b2!.Occupy();
            t1!.Occupy();
            t2!.Occupy();
            await ctxSufficient.Containers.AddAsync(new Container("PAL-B1", blockerItem.Id, 5, b1.Id));
            await ctxSufficient.Containers.AddAsync(new Container("PAL-B2", blockerItem.Id, 5, b2.Id));
            await ctxSufficient.Containers.AddAsync(new Container("PAL-T1", outItem.Id, 20, t1.Id));
            await ctxSufficient.Containers.AddAsync(new Container("PAL-T2", outItem.Id, 20, t2.Id));
            await ctxSufficient.Db.SaveChangesAsync();

            var (_, outbound, _) = BuildServices(ctxSufficient);
            var order = await outbound.CreateAsync(
                null,
                [new OrderLineInput(outItem.Id, 20), new OrderLineInput(outItem.Id, 20)],
                "admin");
            await outbound.AllocateAsync(order.OrderNo, "admin");
            var picking = await outbound.StartPickingAsync(order.OrderNo, "admin");

            Assert.Equal(OutboundOrderStatus.Picking, picking.Status);
            var clearanceTasks = (await ctxSufficient.Tasks.ListAllAsync(type: TransferTaskType.Clearance)).ToList();
            Assert.Equal(2, clearanceTasks.Count);
            Assert.Equal(2, clearanceTasks.Select(t => t.TargetCode).Distinct().Count());
        }
    }

    private static async Task SeedDualBranchLayoutAsync(
        InMemoryWmsTestContext ctx,
        int buffersCount,
        int bufferCapacity)
    {
        // 2×6×1 双支路布局：Row 1 为完整通路（CONVEYOR-01 在 (1,1)），Row 2 Col 1..4 为双支路库位，Col 5..6 为侧挂缓冲位，避免占满主通道
        var warehouse = new Warehouse("双支路清障测试仓", 2, 6, 1);
        await ctx.Layouts.AddWarehouseAsync(warehouse);
        await ctx.Db.SaveChangesAsync();

        var version = new LayoutVersion(warehouse.Id, 1, """{"version":1}""");
        await ctx.Layouts.AddVersionAsync(version);
        await ctx.Db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>
        {
            new(version.Id, 1, 1, 1, GridCellKind.Conveyor, GridDirection.East | GridDirection.South),
            new(version.Id, 1, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 1, 3, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 1, 4, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West),
            new(version.Id, 1, 1, 5, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West),
            new(version.Id, 1, 1, 6, GridCellKind.Aisle, GridDirection.South | GridDirection.West),

            new(version.Id, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East),
            new(version.Id, 1, 2, 2, GridCellKind.Location, GridDirection.West),
            new(version.Id, 1, 2, 3, GridCellKind.Location, GridDirection.East),
            new(version.Id, 1, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.West),
            new(version.Id, 1, 2, 5, buffersCount >= 1 ? GridCellKind.Buffer : GridCellKind.Aisle, GridDirection.North),
            new(version.Id, 1, 2, 6, buffersCount >= 2 ? GridCellKind.Buffer : GridCellKind.Aisle, GridDirection.North),
        };

        var buffers = new List<BufferPosition>();
        if (buffersCount >= 1)
            buffers.Add(new BufferPosition(version.Id, "BUF-L1-R2-C5", 1, 2, 5, bufferCapacity));
        if (buffersCount >= 2)
            buffers.Add(new BufferPosition(version.Id, "BUF-L1-R2-C6", 1, 2, 6, bufferCapacity));

        var locations = new List<Location>();
        for (var col = 1; col <= 4; col++)
            locations.Add(new Location($"R2-C{col:D2}-L01", 2, col, 1));

        await ctx.Layouts.AddGridCellsAsync(cells);
        if (buffers.Count > 0)
            await ctx.Layouts.AddBufferPositionsAsync(buffers);
        await ctx.Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 2, 1, 80),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 1, 1, 1),
        ]);
        await ctx.Locations.AddRangeAsync(locations);
        await ctx.ChargingPolicies.AddAsync(new ChargingPolicy());
        await ctx.SimulationSettings.AddAsync(new SimulationSetting());
        await ctx.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task Inbound_ReceiveAsync_MultiLineOnBlindAlley_ThrowsClearBatchConflictMessage()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync();
        var item = new Item("SKU-BLIND-MULTI", "盲巷多行入库物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (inbound, _, _) = BuildServices(ctx);
        var order = await inbound.CreateAsync(
            null,
            [new OrderLineInput(item.Id, 5), new OrderLineInput(item.Id, 8)],
            operatorName: "admin");

        var ex = await Assert.ThrowsAsync<DomainException>(() => inbound.ReceiveAsync(order.OrderNo, "admin"));
        Assert.Contains("已被同批次前置明细占用", ex.Message);
        Assert.DoesNotContain("未找到在库容器", ex.Message);
        Assert.Equal(InboundOrderStatus.Created, (await inbound.GetByNoAsync(order.OrderNo))!.Status);
        Assert.All(await ctx.Locations.ListAllAsync(), l => Assert.Equal(LocationStatus.Free, l.Status));
        Assert.Empty(await ctx.Tasks.ListAllAsync());
    }

    [Fact]
    public async Task Inbound_CreateAndReceive_MultiConveyorBindingValidationAndProximityAllocation()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedStandardLayoutAsync();

        // 将布局调整为双输送线：CONVEYOR-01 在 (3,1)，CONVEYOR-02 在 (3,4)
        var oldConveyor = ctx.Db.DeviceInstances.Single(d => d.LayoutVersionId == versionId && d.Kind == DeviceKind.Conveyor);
        ctx.Db.DeviceInstances.Remove(oldConveyor);
        await ctx.Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(versionId, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
            new DeviceInstance(versionId, "CONVEYOR-02", DeviceKind.Conveyor, 5202, 3, 4, 1),
        ]);

        var item = new Item("SKU-MULTI-CV", "双口入库物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (inbound, _, _) = BuildServices(ctx);

        // 多条输送线且未指定 sourceConveyorId → 拒绝创建
        var multiEx = await Assert.ThrowsAsync<DomainException>(() =>
            inbound.CreateAsync("IN-NO-CV", [new OrderLineInput(item.Id, 10)], operatorName: "admin"));
        Assert.Contains("多条输送线", multiEx.Message);

        // 传入不存在的输送线编号 → 拒绝创建
        var missingEx = await Assert.ThrowsAsync<DomainException>(() =>
            inbound.CreateAsync("IN-BAD-CV", [new OrderLineInput(item.Id, 10)], sourceConveyorId: "CV-NONE", operatorName: "admin"));
        Assert.Contains("不存在", missingEx.Message);

        // 传入小写输送线编号 → 自动规范化为布局中的 DeviceId，并按该输送线就近分配目标库位
        var order = await inbound.CreateAsync(
            "IN-CV02",
            [new OrderLineInput(item.Id, 10)],
            sourceConveyorId: "conveyor-02",
            operatorName: "admin");
        Assert.Equal("CONVEYOR-02", order.SourceConveyorId);

        var receiving = await inbound.ReceiveAsync(order.OrderNo, "admin");
        var targetLoc = (await ctx.Locations.GetByIdAsync(receiving.Lines.Single().TargetLocationId!.Value))!;
        Assert.Equal("R2-C04-L01", targetLoc.Code);

        var task = (await ctx.Tasks.ListQueuedAsync()).Single();
        Assert.Equal("CONVEYOR-02", task.SourceCode);
        Assert.Equal("R2-C04-L01", task.TargetCode);
    }

    [Fact]
    public async Task Inbound_CreateAsync_ThrowsDomainException_WhenNoConveyorConfigured()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedStandardLayoutAsync();
        var oldConveyor = ctx.Db.DeviceInstances.Single(d => d.LayoutVersionId == versionId && d.Kind == DeviceKind.Conveyor);
        ctx.Db.DeviceInstances.Remove(oldConveyor);

        var item = new Item("SKU-NOCV", "无输送线物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (inbound, _, _) = BuildServices(ctx);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            inbound.CreateAsync("IN-NOCV", [new OrderLineInput(item.Id, 5)], operatorName: "admin"));
        Assert.Contains("未配置输送线", ex.Message);
    }

    [Fact]
    public async Task Outbound_StartPickingAsync_MultiLine_LoadBalancesAcrossConveyorsAndSetsTargetConveyorId()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedStandardLayoutAsync();

        var oldConveyor = ctx.Db.DeviceInstances.Single(d => d.LayoutVersionId == versionId && d.Kind == DeviceKind.Conveyor);
        ctx.Db.DeviceInstances.Remove(oldConveyor);
        await ctx.Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(versionId, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
            new DeviceInstance(versionId, "CONVEYOR-02", DeviceKind.Conveyor, 5202, 3, 4, 1),
        ]);

        var item = new Item("SKU-OUT-BAL", "双口负载均衡物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc2 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        loc1.Occupy();
        loc2.Occupy();
        await ctx.Containers.AddAsync(new Container("PAL-BAL-1", item.Id, 10, loc1.Id));
        await ctx.Containers.AddAsync(new Container("PAL-BAL-2", item.Id, 10, loc2.Id));
        await ctx.Db.SaveChangesAsync();

        var (_, outbound, _) = BuildServices(ctx);
        var order = await outbound.CreateAsync(
            "OUT-BAL-01",
            [new OrderLineInput(item.Id, 10), new OrderLineInput(item.Id, 10)],
            "admin");
        await outbound.AllocateAsync(order.OrderNo, "admin");
        var picking = await outbound.StartPickingAsync(order.OrderNo, "admin");

        Assert.Equal(OutboundOrderStatus.Picking, picking.Status);
        var targetConveyors = picking.Lines.Select(l => l.TargetConveyorId).ToList();
        Assert.Equal(2, targetConveyors.Count);
        Assert.Contains("CONVEYOR-01", targetConveyors);
        Assert.Contains("CONVEYOR-02", targetConveyors);

        var outTasks = (await ctx.Tasks.ListQueuedAsync()).Where(t => t.Type == TransferTaskType.Outbound).ToList();
        Assert.Equal(2, outTasks.Count);
        Assert.Equal(
            targetConveyors.OrderBy(x => x, StringComparer.Ordinal),
            outTasks.Select(t => t.TargetCode).OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Outbound_AllocateAsync_UsesFifoEarliestInboundAtEvenAcrossHigherLayer()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-FIFO-1", "FIFO 跨层物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var locLayer1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var locLayer2 = (await ctx.Locations.GetByCodeAsync("R2-C04-L02"))!;
        locLayer1.Occupy();
        locLayer2.Occupy();

        var newerOnLayer1 = new Container("PAL-NEW-L1", item.Id, 20, locLayer1.Id, new DateTime(2026, 12, 8, 1, 0, 0, DateTimeKind.Utc));
        var olderOnLayer2 = new Container("PAL-OLD-L2", item.Id, 20, locLayer2.Id, new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc));
        await ctx.Containers.AddAsync(newerOnLayer1);
        await ctx.Containers.AddAsync(olderOnLayer2);
        await ctx.Db.SaveChangesAsync();

        var (_, outbound, _) = BuildServices(ctx);
        var order = await outbound.CreateAsync("OUT-FIFO-L2", [new OrderLineInput(item.Id, 20)], "admin");
        var allocated = await outbound.AllocateAsync(order.OrderNo, "admin");

        Assert.Equal(olderOnLayer2.Id, allocated.Lines.Single().ContainerId);
        Assert.Equal(locLayer2.Id, allocated.Lines.Single().SourceLocationId);
    }

    [Fact]
    public async Task Outbound_AllocateAsync_UsesIntraDayEarlierInboundAt_AndPreservesFifoAfterMove()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-FIFO-MOVE", "同日移库 FIFO 物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var locInitial = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var locMovedTarget = (await ctx.Locations.GetByCodeAsync("R2-C04-L02"))!;
        var locNewer = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        locInitial.Occupy();
        locNewer.Occupy();

        var earlierTime = new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Utc);
        var laterSameDay = new DateTime(2026, 12, 8, 6, 30, 0, DateTimeKind.Utc);
        var movedOlder = new Container("PAL-MOVED-OLD", item.Id, 10, locInitial.Id, earlierTime);
        var newerL1 = new Container("PAL-LATER-L1", item.Id, 10, locNewer.Id, laterSameDay);

        // 模拟移库：移动到 2 层深处后仍保留原始 InboundAt 与 BatchNo
        movedOlder.MoveTo(locMovedTarget.Id);
        locInitial.Release();
        locMovedTarget.Occupy();

        await ctx.Containers.AddAsync(newerL1);
        await ctx.Containers.AddAsync(movedOlder);
        await ctx.Db.SaveChangesAsync();

        Assert.Equal(BeijingTime.Normalize(earlierTime), movedOlder.InboundAt);
        Assert.Equal("20261208", movedOlder.BatchNo);

        var (_, outbound, _) = BuildServices(ctx);
        var order = await outbound.CreateAsync("OUT-FIFO-INTRA", [new OrderLineInput(item.Id, 10)], "admin");
        var allocated = await outbound.AllocateAsync(order.OrderNo, "admin");

        Assert.Equal(movedOlder.Id, allocated.Lines.Single().ContainerId);
        Assert.Equal(locMovedTarget.Id, allocated.Lines.Single().SourceLocationId);
    }

    [Fact]
    public async Task WmsTaskCompletionCallback_SkipsIdleChargeTaskWithoutSideEffects()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();

        var idleChargeTask = new TransferTask(
            "TSK-IDLE-CHG-01",
            TransferTaskType.IdleCharge,
            priority: 30,
            sourceCode: "SHUTTLE-01",
            targetCode: "CHG-L1-R1-C3");
        idleChargeTask.Start();
        idleChargeTask.Complete();
        await ctx.Tasks.AddAsync(idleChargeTask);
        await ctx.Db.SaveChangesAsync();

        var (_, _, callback) = BuildServices(ctx);
        await callback.OnTaskCompletedAsync(idleChargeTask.Id);

        Assert.Empty(await ctx.Transactions.ListRecentAsync(10));
        Assert.Empty(await ctx.Containers.ListAllAsync());
    }
}
