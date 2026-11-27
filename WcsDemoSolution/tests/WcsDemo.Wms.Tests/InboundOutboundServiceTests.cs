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
        var locationService = new LocationService(ctx.Locations, strategy, ctx.OperationLogs, ctx.UnitOfWork);
        var relocation = new RelocationService(
            ctx.MoveOrders, ctx.Containers, ctx.Locations, ctx.Layouts, ctx.Tasks,
            ctx.TaskEvents, ctx.OperationLogs, reachability, ctx.UnitOfWork);
        var callback = new WmsTaskCompletionCallback(
            ctx.Tasks, ctx.InboundOrders, ctx.OutboundOrders, ctx.MoveOrders,
            ctx.Containers, ctx.Locations, ctx.Transactions,
            ctx.TaskEvents, ctx.OperationLogs, relocation, ctx.UnitOfWork);
        var inbound = new InboundService(
            ctx.InboundOrders, ctx.Items, ctx.Layouts, ctx.Tasks,
            locationService, reachability, relocation, ctx.OperationLogs, ctx.UnitOfWork);
        var outbound = new OutboundService(
            ctx.OutboundOrders, ctx.Items, ctx.Containers, ctx.Locations, ctx.Layouts,
            ctx.Tasks, reachability, relocation, ctx.OperationLogs, ctx.UnitOfWork);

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

        var order = await inbound.CreateAsync(null, [new OrderLineInput(item.Id, 10)], "admin");
        Assert.Equal(InboundOrderStatus.Created, order.Status);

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
        Assert.Single(await ctx.Containers.ListByItemAsync(item.Id));
        Assert.Single(await ctx.Transactions.ListRecentAsync(10));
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
            "admin");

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
        var createdOrder = await inbound.CreateAsync(null, [new OrderLineInput(item.Id, 10)], "admin");
        var cancelledCreated = await inbound.CancelAsync(createdOrder.OrderNo, "admin");
        Assert.Equal(InboundOrderStatus.Cancelled, cancelledCreated.Status);

        // Receiving 且任务处于 Queued：释放锁位，任务标失败 ORDER_CANCELLED
        var queuedOrder = await inbound.CreateAsync(null, [new OrderLineInput(item.Id, 10)], "admin");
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
        var executingOrder = await inbound.CreateAsync(null, [new OrderLineInput(item.Id, 10)], "admin");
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

        // 故意先插入 Layer2，再插入 Layer1，验证分配按 Layer/Row/Column 升序选择 Layer1
        var cLayer2 = new Container("PAL-L2", item.Id, 15, locLayer2.Id);
        var cLayer1 = new Container("PAL-L1", item.Id, 15, locLayer1Col3.Id);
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

        var inOrder = await inbound.CreateAsync("IN-CUSTOM-01", [new OrderLineInput(item.Id, 12)], "admin");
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

        await Assert.ThrowsAsync<DomainException>(() => inbound.CreateAsync(null, [], "admin"));
        await Assert.ThrowsAsync<DomainException>(() => outbound.CreateAsync(null, [], "admin"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => inbound.CreateAsync(null, [new OrderLineInput(9999, 1)], "admin"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => outbound.CreateAsync(null, [new OrderLineInput(9999, 1)], "admin"));

        await inbound.CreateAsync("IN-DUP-01", [new OrderLineInput(item.Id, 5)], "admin");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            inbound.CreateAsync("IN-DUP-01", [new OrderLineInput(item.Id, 5)], "admin"));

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
}
