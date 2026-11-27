using WcsDemo.Domain.Common;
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
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);
        var service = new LocationService(ctx.Locations, strategy, ctx.OperationLogs, ctx.UnitOfWork);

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
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);
        var service = new LocationService(ctx.Locations, strategy, ctx.OperationLogs, ctx.UnitOfWork);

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

        var service = new InventoryService(ctx.Containers, ctx.Items, ctx.Locations, ctx.Transactions);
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

        var service = new InventoryService(ctx.Containers, ctx.Items, ctx.Locations, ctx.Transactions);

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
}
