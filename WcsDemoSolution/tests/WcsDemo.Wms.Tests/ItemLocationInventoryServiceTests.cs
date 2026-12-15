using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemo.Wms.Tests.TestDoubles;
using Xunit;

namespace WcsDemo.Wms.Tests;

/// <summary>物料、库位分配策略与库存查询服务单元测试。</summary>
public class ItemLocationInventoryServiceTests
{
    [Fact]
    public async Task ItemService_CreateDuplicateSku_ThrowsInvalidOperationException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var service = new ItemService(ctx.Items, ctx.OperationLogs, ctx.UnitOfWork);

        var created = await service.CreateAsync("SKU-A", "测试物料", "箱装", "admin");
        Assert.Equal("SKU-A", created.Sku);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateAsync("SKU-A", "重复物料", null, "admin"));
    }

    [Fact]
    public async Task ItemService_UpdateGetAndList_WorkAndAuditOperationLog()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var service = new ItemService(ctx.Items, ctx.OperationLogs, ctx.UnitOfWork);

        var itemB = await service.CreateAsync("SKU-B", "物料B", null, "op1");
        var itemA = await service.CreateAsync("SKU-A", "物料A", "规格1", "op1");

        var updated = await service.UpdateAsync(itemA.Id, "物料A-新", "规格2", "op2");
        Assert.Equal("物料A-新", updated.Name);
        Assert.Equal("规格2", updated.Specification);

        var fetched = await service.GetByIdAsync(itemA.Id);
        Assert.NotNull(fetched);
        Assert.Equal("物料A-新", fetched!.Name);

        var list = await service.ListAsync();
        Assert.Equal(2, list.Count);
        Assert.Equal("SKU-A", list[0].Sku);
        Assert.Equal("SKU-B", list[1].Sku);

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            service.UpdateAsync(99999, "不存在", null, "op2"));

        var logs = await ctx.OperationLogs.ListRecentAsync(10);
        Assert.Equal(3, logs.Count);
        Assert.All(logs, log => Assert.Equal("Item", log.Category));
    }

    [Fact]
    public async Task DefaultAllocationStrategy_PrefersDirectlyReachableAndSameSkuNearby()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();

        var itemA = new Item("SKU-A", "物料A");
        await ctx.Items.AddAsync(itemA);
        await ctx.Db.SaveChangesAsync();

        // 在 L2 R2-C04-L02 放一个同 SKU 容器，L1 与 L2 空位中应优先同 SKU 且最近邻层/排/列
        var locOccupiedL2 = await ctx.Locations.GetByCodeAsync("R2-C04-L02");
        locOccupiedL2!.Occupy();
        await ctx.Containers.AddAsync(new Container("PAL-EXIST", itemA.Id, 10, locOccupiedL2.Id));
        await ctx.Db.SaveChangesAsync();

        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(
            ctx.Locations, ctx.Containers, reachability);

        var chosen = await strategy.AllocateAsync(itemA.Id);

        Assert.NotNull(chosen);
        // 第 2 层距离 R2-C04-L02 最近的空闲直达库位为 R2-C03-L02
        Assert.Equal("R2-C03-L02", chosen!.Code);
    }

    [Fact]
    public async Task DefaultAllocationStrategy_PrefersDirectlyReachableOverCloserClearanceRequiredSameSku()
    {
        await using var ctx = new InMemoryWmsTestContext();
        // 盲巷道布局：Row 2 唯一入口在 (2,1)，向东串联 (2,2)-(2,3)-(2,4)
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);

        var itemA = new Item("SKU-A", "同SKU物料");
        var otherItem = new Item("SKU-OTHER", "阻挡物料");
        await ctx.Items.AddAsync(itemA);
        await ctx.Items.AddAsync(otherItem);
        await ctx.Db.SaveChangesAsync();

        // (2,4) 放同 SKU 参考容器，(2,2) 放阻挡容器，使更近的 (2,3)（距离 1）需清障，而稍远的 (2,1)（距离 3）直达
        var locBlocker = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var locRefSameSku = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;
        locBlocker.Occupy();
        locRefSameSku.Occupy();
        await ctx.Containers.AddAsync(new Container("PAL-BLOCK", otherItem.Id, 5, locBlocker.Id));
        await ctx.Containers.AddAsync(new Container("PAL-SAME", itemA.Id, 10, locRefSameSku.Id));
        await ctx.Db.SaveChangesAsync();

        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);

        var chosen = await strategy.AllocateAsync(itemA.Id);

        Assert.NotNull(chosen);
        Assert.Equal("R2-C01-L01", chosen!.Code);
    }

    [Fact]
    public async Task DefaultAllocationStrategy_WithoutSameSku_OrdersByRowColumnLayerAndRespectsExclusions()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();

        var item = new Item("SKU-NEW", "新物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);

        // 无同 SKU 参考点时按 Row, Column, Layer 升序：首选 R2-C01-L01
        var first = await strategy.AllocateAsync(item.Id);
        Assert.NotNull(first);
        Assert.Equal("R2-C01-L01", first!.Code);

        // 排除 R2-C01-L01 后应顺延到 R2-C01-L02
        var second = await strategy.AllocateAsync(item.Id, new HashSet<long> { first.Id });
        Assert.NotNull(second);
        Assert.Equal("R2-C01-L02", second!.Code);
    }

    [Fact]
    public async Task DefaultAllocationStrategy_FallsBackToClearableCandidateWhenNoneDirectlyReachable()
    {
        await using var ctx = new InMemoryWmsTestContext();
        // 盲巷道布局：Row 2 唯一入口在 (2,1)，向东串联 (2,2)-(2,3)-(2,4)
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);

        var otherItem = new Item("SKU-OTHER", "占位物料");
        var targetItem = new Item("SKU-TARGET", "目标物料");
        await ctx.Items.AddAsync(otherItem);
        await ctx.Items.AddAsync(targetItem);
        await ctx.Db.SaveChangesAsync();

        // 占用入口库位 R2-C01-L01，使得其余空闲库位 R2-C02..C04 均非直达但可清障
        var entryLoc = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        entryLoc.Occupy();
        await ctx.Containers.AddAsync(new Container("PAL-BLOCK", otherItem.Id, 5, entryLoc.Id));
        await ctx.Db.SaveChangesAsync();

        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);

        var chosen = await strategy.AllocateAsync(targetItem.Id);
        Assert.NotNull(chosen);
        Assert.Equal("R2-C02-L01", chosen!.Code);
    }

    [Fact]
    public async Task DefaultAllocationStrategy_WhenAllFreeLocationsUnclearable_ReturnsNull()
    {
        await using var ctx = new InMemoryWmsTestContext();
        // 无任何缓冲位（buffersPerLayer = 0）的盲巷道
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 0);

        var item = new Item("SKU-1", "物料1");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        // 入口库位锁定且无缓冲位，后续空位既不直达也无法清障
        var entryLoc = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        entryLoc.Lock();
        await ctx.Db.SaveChangesAsync();

        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);

        var chosen = await strategy.AllocateAsync(item.Id);
        Assert.Null(chosen);
    }

    [Fact]
    public async Task LocationService_DisableAndEnable_AuditsOperationLog()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var service = CreateLocationService(ctx);

        var loc = await ctx.Locations.GetByCodeAsync("R2-C01-L01");
        var disabled = await service.DisableAsync(loc!.Id, "admin");
        Assert.Equal(LocationStatus.Disabled, disabled.Status);

        var enabled = await service.EnableAsync(loc.Id, "admin");
        Assert.Equal(LocationStatus.Free, enabled.Status);
        Assert.Equal(2, (await ctx.OperationLogs.ListRecentAsync(10)).Count);
    }

    [Fact]
    public async Task LocationService_ListFilterAndInvalidTransitions_WorkAsExpected()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var service = CreateLocationService(ctx);

        var locL1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        await service.DisableAsync(locL1.Id, "admin");

        var disabledList = await service.ListAsync(status: LocationStatus.Disabled);
        Assert.Single(disabledList);
        Assert.Equal("R2-C01-L01", disabledList[0].Code);

        var layer2Free = await service.ListAsync(status: LocationStatus.Free, layer: 2);
        Assert.Equal(4, layer2Free.Count);

        var fetched = await service.GetByIdAsync(locL1.Id);
        Assert.NotNull(fetched);

        // 禁用态再次禁用应抛出 DomainException
        await Assert.ThrowsAsync<DomainException>(() => service.DisableAsync(locL1.Id, "admin"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.EnableAsync(99999, "admin"));
    }

    [Fact]
    public async Task InventoryService_ListsContainersAndTransactions()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-1", "物料1");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc = await ctx.Locations.GetByCodeAsync("R2-C01-L01");
        loc!.Occupy();
        var container = new Container("PAL-01", item.Id, 20, loc.Id);
        await ctx.Containers.AddAsync(container);
        await ctx.Db.SaveChangesAsync();

        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Inbound, item.Id, 20, container.Id, null, loc.Id, "IN-001"));
        await ctx.Db.SaveChangesAsync();

        var service = new InventoryService(ctx.Containers, ctx.Items, ctx.Locations, ctx.Transactions, ctx.Layouts, ctx.Tasks);
        var list = await service.ListContainersAsync(itemId: item.Id);
        var txList = await service.ListTransactionsAsync(container.Id);

        Assert.Single(list);
        Assert.Equal("R2-C01-L01", list[0].LocationCode);
        Assert.Single(txList);
        Assert.Equal(InventoryTransactionType.Inbound, txList[0].Type);
    }

    [Fact]
    public async Task InventoryService_FilterBySkuStatusAndGetById_WorkProperly()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();

        var item1 = new Item("SKU-1", "物料1");
        var item2 = new Item("SKU-2", "物料2");
        await ctx.Items.AddAsync(item1);
        await ctx.Items.AddAsync(item2);
        await ctx.Db.SaveChangesAsync();

        var loc1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc2 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        loc1.Occupy();
        loc2.Occupy();

        var c1 = new Container("PAL-01", item1.Id, 10, loc1.Id);
        var c2 = new Container("PAL-02", item2.Id, 15, loc2.Id);
        c2.Ship();
        await ctx.Containers.AddAsync(c1);
        await ctx.Containers.AddAsync(c2);
        await ctx.Db.SaveChangesAsync();

        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Inbound, item1.Id, 10, c1.Id, null, loc1.Id, "IN-001"));
        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Outbound, item2.Id, 15, c2.Id, loc2.Id, null, "OUT-001"));
        await ctx.Db.SaveChangesAsync();

        var service = new InventoryService(ctx.Containers, ctx.Items, ctx.Locations, ctx.Transactions, ctx.Layouts, ctx.Tasks);

        var bySku = await service.ListContainersAsync(sku: "SKU-1");
        Assert.Single(bySku);
        Assert.Equal("PAL-01", bySku[0].Barcode);
        Assert.Equal(2, bySku[0].Row);
        Assert.Equal(1, bySku[0].Column);
        Assert.Equal(1, bySku[0].Layer);

        var unknownSku = await service.ListContainersAsync(sku: "SKU-NONE");
        Assert.Empty(unknownSku);

        var outboundOnly = await service.ListContainersAsync(status: ContainerStatus.Outbound);
        Assert.Single(outboundOnly);
        Assert.Null(outboundOnly[0].LocationCode);

        var detail = await service.GetContainerByIdAsync(c1.Id);
        Assert.NotNull(detail);
        Assert.Equal("物料1", detail!.ItemName);

        Assert.Null(await service.GetContainerByIdAsync(99999));

        var recentTx = await service.ListTransactionsAsync(take: 10);
        Assert.Equal(2, recentTx.Count);
        Assert.Contains(recentTx, t => t.ToLocationCode == "R2-C01-L01" && t.ContainerBarcode == "PAL-01");
        Assert.Contains(recentTx, t => t.FromLocationCode == "R2-C02-L01" && t.ContainerBarcode == "PAL-02");

        await Assert.ThrowsAsync<DomainException>(() => service.ListTransactionsAsync(take: 0));
        await Assert.ThrowsAsync<DomainException>(() => service.ListTransactionsAsync(take: -1));
        await Assert.ThrowsAsync<DomainException>(() => service.ListTransactionsAsync(take: 501));
    }

    private static LocationService CreateLocationService(InMemoryWmsTestContext ctx)
    {
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);
        return new LocationService(
            ctx.Locations,
            strategy,
            ctx.Containers,
            ctx.Items,
            ctx.Transactions,
            ctx.Tasks,
            ctx.OperationLogs,
            ctx.UnitOfWork);
    }

    [Fact]
    public async Task UpdateManuallyAsync_FreeToOccupied_CreatesContainerAndLogsAuditAndTransaction()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-MAN-1", "手动入库物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var service = CreateLocationService(ctx);
        var loc = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;

        var updated = await service.UpdateManuallyAsync(
            loc.Id,
            new UpdateLocationManualRequest(
                LocationStatus.Occupied,
                HasContainer: true,
                ContainerBarcode: "PAL-MAN-01",
                ItemId: item.Id,
                Quantity: 12,
                Remark: "人工盘点补录"),
            "op1");

        Assert.Equal(LocationStatus.Occupied, updated.Status);

        var container = await ctx.Containers.GetByLocationAsync(loc.Id);
        Assert.NotNull(container);
        Assert.Equal("PAL-MAN-01", container!.Barcode);
        Assert.Equal(item.Id, container.ItemId);
        Assert.Equal(12, container.Quantity);
        Assert.Equal(ContainerStatus.InStock, container.Status);

        var txs = await ctx.Transactions.ListByContainerAsync(container.Id);
        Assert.Single(txs);
        Assert.Equal(InventoryTransactionType.ManualAdjust, txs[0].Type);
        Assert.Equal(12, txs[0].Quantity);
        Assert.Null(txs[0].FromLocationId);
        Assert.Equal(loc.Id, txs[0].ToLocationId);

        var logs = await ctx.OperationLogs.ListRecentAsync(10);
        Assert.Contains(logs, l => l.Category == "Location" && l.UserName == "op1");
    }

    [Fact]
    public async Task UpdateManuallyAsync_OccupiedToFree_ClearsContainerAndUpdatesStatus()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-MAN-2", "清空物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        loc.Occupy();
        var container = new Container("PAL-CLR-01", item.Id, 8, loc.Id);
        await ctx.Containers.AddAsync(container);
        await ctx.Db.SaveChangesAsync();

        var service = CreateLocationService(ctx);

        // 空闲态不允许携带在库容器
        await Assert.ThrowsAsync<DomainException>(() => service.UpdateManuallyAsync(
            loc.Id,
            new UpdateLocationManualRequest(LocationStatus.Free, HasContainer: true, "PAL-CLR-01", item.Id, 8, null),
            "op1"));

        var updated = await service.UpdateManuallyAsync(
            loc.Id,
            new UpdateLocationManualRequest(LocationStatus.Free, HasContainer: false, null, null, null, "人工清零"),
            "op1");

        Assert.Equal(LocationStatus.Free, updated.Status);
        var cleared = await ctx.Containers.GetByIdAsync(container.Id);
        Assert.NotNull(cleared);
        Assert.Equal(ContainerStatus.Outbound, cleared!.Status);
        Assert.Null(cleared.LocationId);

        var txs = await ctx.Transactions.ListByContainerAsync(container.Id);
        Assert.Single(txs);
        Assert.Equal(InventoryTransactionType.ManualAdjust, txs[0].Type);
        Assert.Equal(8, txs[0].Quantity);
        Assert.Equal(loc.Id, txs[0].FromLocationId);
        Assert.Null(txs[0].ToLocationId);
    }

    [Fact]
    public async Task UpdateManuallyAsync_OccupiedEditContainerInfo_UpdatesBarcodeItemAndQuantity()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item1 = new Item("SKU-EDIT-1", "物料1");
        var item2 = new Item("SKU-EDIT-2", "物料2");
        await ctx.Items.AddAsync(item1);
        await ctx.Items.AddAsync(item2);
        await ctx.Db.SaveChangesAsync();

        var loc1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc2 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        loc1.Occupy();
        loc2.Occupy();
        var c1 = new Container("PAL-EDIT-1", item1.Id, 10, loc1.Id);
        var c2 = new Container("PAL-OTHER", item1.Id, 5, loc2.Id);
        await ctx.Containers.AddAsync(c1);
        await ctx.Containers.AddAsync(c2);
        await ctx.Db.SaveChangesAsync();

        var service = CreateLocationService(ctx);

        // 与其他容器条码冲突抛 DomainException
        await Assert.ThrowsAsync<DomainException>(() => service.UpdateManuallyAsync(
            loc1.Id,
            new UpdateLocationManualRequest(LocationStatus.Occupied, true, "PAL-OTHER", item2.Id, 20, null),
            "op1"));

        var updated = await service.UpdateManuallyAsync(
            loc1.Id,
            new UpdateLocationManualRequest(LocationStatus.Occupied, true, "PAL-EDIT-NEW", item2.Id, 25, "修正账实"),
            "op1");

        Assert.Equal(LocationStatus.Occupied, updated.Status);
        var edited = await ctx.Containers.GetByIdAsync(c1.Id);
        Assert.Equal("PAL-EDIT-NEW", edited!.Barcode);
        Assert.Equal(item2.Id, edited.ItemId);
        Assert.Equal(25, edited.Quantity);

        var txs = await ctx.Transactions.ListByContainerAsync(c1.Id);
        Assert.NotEmpty(txs);
        Assert.All(txs, t => Assert.Equal(InventoryTransactionType.ManualAdjust, t.Type));
    }

    [Fact]
    public async Task UpdateManuallyAsync_RejectsWhenActiveTaskOrStagedContainerReferencesLocation()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-GUARD", "防护物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc2 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc3 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;

        // 1. 存在 Queued / Executing / WaitingPickup 任务引用时抛 InvalidOperationException (409)
        var activeTask = new WcsDemo.Domain.Wcs.TransferTask(
            "TSK-ACT-1", WcsDemo.Domain.Wcs.TransferTaskType.Inbound, 50, "CONVEYOR-01", loc1.Code, "IN-ACT");
        await ctx.Tasks.AddAsync(activeTask);
        await ctx.Db.SaveChangesAsync();

        var service = CreateLocationService(ctx);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateManuallyAsync(
            loc1.Id,
            new UpdateLocationManualRequest(LocationStatus.Occupied, true, "PAL-G1", item.Id, 5, null),
            "op1"));

        // 2. 存在 Staged 容器引用 OriginalLocationId 时抛 InvalidOperationException (409)
        loc2.Occupy();
        var stagedContainer = new Container("PAL-STAGED", item.Id, 5, loc2.Id);
        stagedContainer.StageTo(bufferPositionId: 1, originalLocationId: loc2.Id, parentTaskId: 100);
        await ctx.Containers.AddAsync(stagedContainer);
        await ctx.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateManuallyAsync(
            loc2.Id,
            new UpdateLocationManualRequest(LocationStatus.Free, false, null, null, null, null),
            "op1"));

        // 3. 任务为 Failed / Completed 时允许人工恢复修改
        var failedTask = new WcsDemo.Domain.Wcs.TransferTask(
            "TSK-FAIL-1", WcsDemo.Domain.Wcs.TransferTaskType.Inbound, 50, "CONVEYOR-01", loc3.Code, "IN-FAIL");
        failedTask.Start();
        failedTask.Fail("DEVICE_RESET");
        await ctx.Tasks.AddAsync(failedTask);
        await ctx.Db.SaveChangesAsync();

        var recovered = await service.UpdateManuallyAsync(
            loc3.Id,
            new UpdateLocationManualRequest(LocationStatus.Occupied, true, "PAL-REC-1", item.Id, 9, "失败任务人工恢复"),
            "admin");
        Assert.Equal(LocationStatus.Occupied, recovered.Status);
    }

    [Fact]
    public async Task InventoryService_FilterByBatchNo_SupportsHyphenatedAndCombinedFilters()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();

        var item1 = new Item("SKU-B1", "批次物料1");
        var item2 = new Item("SKU-B2", "批次物料2");
        await ctx.Items.AddAsync(item1);
        await ctx.Items.AddAsync(item2);
        await ctx.Db.SaveChangesAsync();

        var loc1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc2 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc3 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        loc1.Occupy();
        loc2.Occupy();
        loc3.Occupy();

        var tDec07 = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
        var tDec08 = new DateTime(2026, 12, 8, 2, 30, 0, DateTimeKind.Utc);
        var expectedDec07 = BeijingTime.Normalize(tDec07);
        var expectedDec08 = BeijingTime.Normalize(tDec08);

        var c1 = new Container("PAL-B-01", item1.Id, 10, loc1.Id, tDec08, "20261208");
        var c2 = new Container("PAL-B-02", item1.Id, 10, loc2.Id, tDec07, "20261207");
        var c3 = new Container("PAL-B-03", item2.Id, 10, loc3.Id, tDec08, "20261208");
        c3.Ship();
        await ctx.Containers.AddAsync(c1);
        await ctx.Containers.AddAsync(c2);
        await ctx.Containers.AddAsync(c3);
        await ctx.Db.SaveChangesAsync();

        var service = new InventoryService(ctx.Containers, ctx.Items, ctx.Locations, ctx.Transactions, ctx.Layouts, ctx.Tasks);

        var byCompact = await service.ListContainersAsync(batchNo: "20261208");
        Assert.Equal(2, byCompact.Count);
        Assert.All(byCompact, v => Assert.Equal("20261208", v.BatchNo));

        var byHyphenated = await service.ListContainersAsync(batchNo: "2026-12-08");
        Assert.Equal(2, byHyphenated.Count);
        Assert.Contains(byHyphenated, v => v.Barcode == "PAL-B-01" && v.InboundAt == expectedDec08);

        var combined = await service.ListContainersAsync(sku: "SKU-B1", status: ContainerStatus.InStock, batchNo: "2026-12-08");
        var only = Assert.Single(combined);
        Assert.Equal("PAL-B-01", only.Barcode);
        Assert.Equal("20261208", only.BatchNo);
        Assert.Equal(expectedDec08, only.InboundAt);

        var detail = await service.GetContainerByIdAsync(c2.Id);
        Assert.NotNull(detail);
        Assert.Equal("20261207", detail!.BatchNo);
        Assert.Equal(expectedDec07, detail.InboundAt);

        await Assert.ThrowsAsync<DomainException>(() => service.ListContainersAsync(batchNo: "---"));
    }

    [Fact]
    public async Task UpdateManuallyAsync_SupportsBatchNoSetUpdatePreserveAndWhitespaceFallback()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-BATCH-MAN", "人工批次物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var service = CreateLocationService(ctx);
        var loc1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc2 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;

        // 1. 显式传入带短横线 BatchNo → 自动规范化落库
        await service.UpdateManuallyAsync(
            loc1.Id,
            new UpdateLocationManualRequest(LocationStatus.Occupied, true, "PAL-MB-01", item.Id, 10, "补录批次", BatchNo: "2026-12-05"),
            "op1");
        var c1 = (await ctx.Containers.GetByLocationAsync(loc1.Id))!;
        Assert.Equal("20261205", c1.BatchNo);

        // 2. 传入空白 BatchNo → 归一化为 null 走默认北京时间切日，不抛异常
        await service.UpdateManuallyAsync(
            loc2.Id,
            new UpdateLocationManualRequest(LocationStatus.Occupied, true, "PAL-MB-02", item.Id, 10, "空白批次", BatchNo: "   "),
            "op1");
        var c2 = (await ctx.Containers.GetByLocationAsync(loc2.Id))!;
        Assert.Equal(Container.FormatBatchNo(c2.InboundAt), c2.BatchNo);

        // 3. 就地编辑时 BatchNo 为空白或 null → 保留原批次号
        await service.UpdateManuallyAsync(
            loc1.Id,
            new UpdateLocationManualRequest(LocationStatus.Occupied, true, "PAL-MB-01", item.Id, 12, "改数量不改批次", BatchNo: "  "),
            "op1");
        Assert.Equal("20261205", (await ctx.Containers.GetByIdAsync(c1.Id))!.BatchNo);

        // 4. 仅修改批次号（条码/物料/数量均不变）→ 更新批次号并记录 ManualAdjust 流水
        var txCountBefore = (await ctx.Transactions.ListByContainerAsync(c1.Id)).Count;
        await service.UpdateManuallyAsync(
            loc1.Id,
            new UpdateLocationManualRequest(LocationStatus.Occupied, true, "PAL-MB-01", item.Id, 12, "修正批次", BatchNo: "2026-12-06"),
            "op1");
        Assert.Equal("20261206", (await ctx.Containers.GetByIdAsync(c1.Id))!.BatchNo);
        var txsAfter = await ctx.Transactions.ListByContainerAsync(c1.Id);
        Assert.Equal(txCountBefore + 1, txsAfter.Count);
        Assert.Equal(InventoryTransactionType.ManualAdjust, txsAfter.First().Type);
    }

    [Fact]
    public async Task InventoryService_ResolvesBufferCodesOriginalLocationCodeAndStagedByTaskNo()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedStandardLayoutAsync();

        var item = new Item("SKU-STG", "暂存测试物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var origLoc = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var buffer = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).First(b => b.Layer == 1);
        var parentTask = new TransferTask("TSK-PARENT-STG", TransferTaskType.Outbound, 50, "R2-C02-L01", "CONVEYOR-01", "OUT-STG");
        await ctx.Tasks.AddAsync(parentTask);
        await ctx.Db.SaveChangesAsync();

        var container = new Container("PAL-STG-01", item.Id, 6, origLoc.Id);
        container.StageTo(buffer.Id, origLoc.Id, parentTask.Id);
        await ctx.Containers.AddAsync(container);
        await ctx.Db.SaveChangesAsync();

        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Clearance,
            item.Id,
            6,
            container.Id,
            fromLocationId: origLoc.Id,
            toLocationId: null,
            orderNo: "CLR-STG-01",
            fromBufferId: null,
            toBufferId: buffer.Id));
        await ctx.Db.SaveChangesAsync();

        var service = new InventoryService(
            ctx.Containers,
            ctx.Items,
            ctx.Locations,
            ctx.Transactions,
            ctx.Layouts,
            ctx.Tasks);

        var list = await service.ListContainersAsync(status: ContainerStatus.Staged);
        var staged = Assert.Single(list);
        Assert.Equal(buffer.Code, staged.StagingBufferCode);
        Assert.Equal("R2-C01-L01", staged.OriginalLocationCode);
        Assert.Equal("TSK-PARENT-STG", staged.StagedByTaskNo);

        var detail = await service.GetContainerByIdAsync(container.Id);
        Assert.NotNull(detail);
        Assert.Equal(buffer.Code, detail!.StagingBufferCode);
        Assert.Equal("R2-C01-L01", detail.OriginalLocationCode);
        Assert.Equal("TSK-PARENT-STG", detail.StagedByTaskNo);

        var txs = await service.ListTransactionsAsync(container.Id);
        var tx = Assert.Single(txs);
        Assert.Equal("R2-C01-L01", tx.FromLocationCode);
        Assert.Null(tx.FromBufferCode);
        Assert.Equal(buffer.Code, tx.ToBufferCode);
    }

    [Fact]
    public async Task InventoryService_ListTransactionsAsync_FallbacksToSingleTransferTaskAfterLocationRebuild()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedStandardLayoutAsync();

        var item = new Item("SKU-REBUILD", "重建回溯物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc2 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var buffer = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).First(b => b.Layer == 1);

        var container = new Container("PAL-REBUILD-01", item.Id, 10, loc2.Id);
        await ctx.Containers.AddAsync(container);
        await ctx.Db.SaveChangesAsync();

        await ctx.Tasks.AddAsync(new TransferTask("TSK-MOV-RB", TransferTaskType.Move, 50, loc1.Code, loc2.Code, "MOV-RB-01"));
        await ctx.Tasks.AddAsync(new TransferTask("TSK-CLR-RB", TransferTaskType.Clearance, 80, loc1.Code, buffer.Code, "CLR-RB-01"));
        await ctx.Tasks.AddAsync(new TransferTask("TSK-RST-RB", TransferTaskType.Restore, 70, buffer.Code, loc1.Code, "RST-RB-01"));
        await ctx.Tasks.AddAsync(new TransferTask("TSK-IN-RB", TransferTaskType.Inbound, 50, "CONVEYOR-01", loc1.Code, "IN-RB-01"));
        // 构造同单号多任务场景：回溯应因不唯一而跳过
        await ctx.Tasks.AddAsync(new TransferTask("TSK-DUP-1", TransferTaskType.Move, 50, loc1.Code, loc2.Code, "MOV-DUP-01"));
        await ctx.Tasks.AddAsync(new TransferTask("TSK-DUP-2", TransferTaskType.Move, 50, loc2.Code, loc1.Code, "MOV-DUP-01"));

        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Move, item.Id, 10, container.Id, loc1.Id, loc2.Id, "MOV-RB-01"));
        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Clearance, item.Id, 10, container.Id, loc1.Id, null, "CLR-RB-01", fromBufferId: null, toBufferId: buffer.Id));
        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Restore, item.Id, 10, container.Id, null, loc1.Id, "RST-RB-01", fromBufferId: buffer.Id, toBufferId: null));
        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Inbound, item.Id, 10, container.Id, null, loc1.Id, "IN-RB-01"));
        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Move, item.Id, 10, container.Id, loc1.Id, loc2.Id, "MOV-DUP-01"));
        await ctx.Db.SaveChangesAsync();

        // 模拟布局重发清空 Locations（旧库位主键不再存在）
        await ctx.Locations.RemoveAllAsync();
        await ctx.Db.SaveChangesAsync();

        var service = new InventoryService(
            ctx.Containers,
            ctx.Items,
            ctx.Locations,
            ctx.Transactions,
            ctx.Layouts,
            ctx.Tasks);

        var txs = await service.ListTransactionsAsync(container.Id);
        Assert.Equal(5, txs.Count);

        var moveTx = Assert.Single(txs, t => t.OrderNo == "MOV-RB-01");
        Assert.Equal("R2-C01-L01", moveTx.FromLocationCode);
        Assert.Equal("R2-C02-L01", moveTx.ToLocationCode);

        var clrTx = Assert.Single(txs, t => t.OrderNo == "CLR-RB-01");
        Assert.Equal("R2-C01-L01", clrTx.FromLocationCode);
        Assert.Equal(buffer.Code, clrTx.ToBufferCode);

        var rstTx = Assert.Single(txs, t => t.OrderNo == "RST-RB-01");
        Assert.Equal(buffer.Code, rstTx.FromBufferCode);
        Assert.Equal("R2-C01-L01", rstTx.ToLocationCode);

        var inboundTx = Assert.Single(txs, t => t.OrderNo == "IN-RB-01");
        Assert.Null(inboundTx.ToLocationCode);

        var dupMoveTx = Assert.Single(txs, t => t.OrderNo == "MOV-DUP-01");
        Assert.Null(dupMoveTx.FromLocationCode);
        Assert.Null(dupMoveTx.ToLocationCode);
    }
}
