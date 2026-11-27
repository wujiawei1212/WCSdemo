using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemo.Wms.Tests.TestDoubles;

namespace WcsDemo.Wms.Tests;

public sealed class ReachabilityServiceTests
{
    private static ReachabilityService CreateService(InMemoryWmsTestContext ctx) =>
        new(ctx.Layouts, ctx.Locations, ctx.Containers);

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
        var container = new Container(barcode, item.Id, 1, location.Id);
        await ctx.Containers.AddAsync(container);
        await ctx.Db.SaveChangesAsync();
        return (item, container);
    }

    [Fact]
    public async Task Inbound_DirectlyReachable_ReturnsNoClearanceSteps()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync();
        var target = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var svc = CreateService(ctx);

        var isDirect = await svc.IsLocationDirectlyReachableForInboundAsync(target);
        var plan = await svc.PlanForInboundOrOutboundAsync(target);

        Assert.True(isDirect);
        Assert.True(plan.IsDirectlyReachable);
        Assert.Empty(plan.ClearanceSteps);
    }

    [Fact]
    public async Task Inbound_TargetAlreadyLocked_IsNotTreatedAsSelfObstacle()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync();
        var target = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        target.Lock();
        await ctx.Db.SaveChangesAsync();
        var svc = CreateService(ctx);

        var isDirect = await svc.IsLocationDirectlyReachableForInboundAsync(target);
        var plan = await svc.PlanForInboundOrOutboundAsync(target);

        Assert.True(isDirect);
        Assert.True(plan.IsDirectlyReachable);
        Assert.Empty(plan.ClearanceSteps);
    }

    [Fact]
    public async Task Inbound_BlockedBySingleContainer_PlansOneClearanceStep()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var (_, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var buffer = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).Single();
        var svc = CreateService(ctx);

        Assert.False(await svc.IsLocationDirectlyReachableForInboundAsync(loc22));

        var plan = await svc.PlanForInboundOrOutboundAsync(loc22);

        Assert.False(plan.IsDirectlyReachable);
        var step = Assert.Single(plan.ClearanceSteps);
        Assert.Equal(c21.Id, step.ContainerId);
        Assert.Equal(loc21.Id, step.SourceLocationId);
        Assert.Equal(buffer.Id, step.TargetBufferId);
        Assert.Equal(1, step.Layer);
    }

    [Fact]
    public async Task Inbound_BlindAlleyChain_ClearsBlockersFromNearestToFarthest()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 2);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var (item, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var (_, c22) = await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);
        var buffers = await ctx.Layouts.ListBufferPositionsAsync(versionId);
        var buf14 = buffers.Single(b => b.Column == 4);
        var buf12 = buffers.Single(b => b.Column == 2);
        var svc = CreateService(ctx);

        var plan = await svc.PlanForInboundOrOutboundAsync(loc23);

        Assert.False(plan.IsDirectlyReachable);
        Assert.Equal(2, plan.ClearanceSteps.Count);
        Assert.Equal(c21.Id, plan.ClearanceSteps[0].ContainerId);
        Assert.Equal(loc21.Id, plan.ClearanceSteps[0].SourceLocationId);
        Assert.Equal(buf14.Id, plan.ClearanceSteps[0].TargetBufferId);

        Assert.Equal(c22.Id, plan.ClearanceSteps[1].ContainerId);
        Assert.Equal(loc22.Id, plan.ClearanceSteps[1].SourceLocationId);
        Assert.Equal(buf12.Id, plan.ClearanceSteps[1].TargetBufferId);
    }

    [Fact]
    public async Task Inbound_SkipsOccupiedBuffer_AndUsesNextAvailableBuffer()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 2);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc24 = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;
        var (item, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var (_, c24) = await SeedOccupiedAsync(ctx, loc24, "CTN-24", item);
        var buffers = await ctx.Layouts.ListBufferPositionsAsync(versionId);
        var buf14 = buffers.Single(b => b.Column == 4);
        var buf12 = buffers.Single(b => b.Column == 2);

        // 将 (2,4) 的容器模拟为已暂存到 (1,4) 缓冲位
        loc24.Release();
        c24.StageTo(buf14.Id, loc24.Id, parentTaskId: 999);
        await ctx.Db.SaveChangesAsync();

        var svc = CreateService(ctx);
        var plan = await svc.PlanForInboundOrOutboundAsync(loc22);

        var step = Assert.Single(plan.ClearanceSteps);
        Assert.Equal(c21.Id, step.ContainerId);
        Assert.Equal(buf12.Id, step.TargetBufferId);
    }

    [Fact]
    public async Task Inbound_UsesMultiCapacityBuffer_WhenCapacityAllows()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 2, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var (item, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var (_, c22) = await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);
        var buf14 = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).Single();
        var svc = CreateService(ctx);

        var plan = await svc.PlanForInboundOrOutboundAsync(loc23);

        Assert.Equal(2, plan.ClearanceSteps.Count);
        Assert.Equal(c21.Id, plan.ClearanceSteps[0].ContainerId);
        Assert.Equal(buf14.Id, plan.ClearanceSteps[0].TargetBufferId);
        Assert.Equal(c22.Id, plan.ClearanceSteps[1].ContainerId);
        Assert.Equal(buf14.Id, plan.ClearanceSteps[1].TargetBufferId);
    }

    [Fact]
    public async Task Inbound_InsufficientBuffers_ThrowsDomainException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var (item, _) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);
        var svc = CreateService(ctx);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            svc.PlanForInboundOrOutboundAsync(loc23));
        Assert.Contains("缓冲位不足", ex.Message);
    }

    [Fact]
    public async Task Inbound_BlockedByLockedLocation_ThrowsDomainException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync();
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        loc21.Lock();
        await ctx.Db.SaveChangesAsync();
        var svc = CreateService(ctx);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            svc.PlanForInboundOrOutboundAsync(loc22));
        Assert.Contains("锁定", ex.Message);
    }

    [Fact]
    public async Task Inbound_TopologicallyDisconnected_ThrowsDomainException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync();
        // 手动将 (2,4) 断开连通性
        var cell24 = (await ctx.Layouts.ListGridCellsAsync(versionId))
            .Single(c => c.Layer == 1 && c.Row == 2 && c.Column == 4);
        cell24.Update(GridCellKind.Location, GridDirection.None);
        var cell23 = (await ctx.Layouts.ListGridCellsAsync(versionId))
            .Single(c => c.Layer == 1 && c.Row == 2 && c.Column == 3);
        cell23.Update(GridCellKind.Location, GridDirection.West);
        await ctx.Db.SaveChangesAsync();

        var loc24 = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;
        var svc = CreateService(ctx);

        Assert.False(await svc.IsLocationDirectlyReachableForInboundAsync(loc24));
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            svc.PlanForInboundOrOutboundAsync(loc24));
        Assert.Contains("拓扑不可达", ex.Message);
    }

    [Fact]
    public async Task Outbound_ZeroOneBfs_PicksZeroBlockerRouteOverBlockedRoute()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync(singleEntryRow2: false);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var (item, _) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);
        var svc = CreateService(ctx);

        // (1,4) HoistAccess -> (2,4) -> (2,3) -> (2,2) 无任何阻挡
        var plan = await svc.PlanForInboundOrOutboundAsync(loc22);

        Assert.True(plan.IsDirectlyReachable);
        Assert.Empty(plan.ClearanceSteps);
    }

    [Fact]
    public async Task Move_SameLayer_SourceInFrontOfTarget_DoesNotClearSource()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync();
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var svc = CreateService(ctx);

        var plan = await svc.PlanForMoveAsync(loc21, loc22);

        Assert.True(plan.IsDirectlyReachable);
        Assert.Empty(plan.ClearanceSteps);
    }

    [Fact]
    public async Task Move_SameLayer_SourceDeeperThanTarget_ClearsFrontBlockerOnly()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var (item, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        await SeedOccupiedAsync(ctx, loc23, "CTN-23", item);
        var buf14 = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).Single();
        var svc = CreateService(ctx);

        var plan = await svc.PlanForMoveAsync(loc23, loc22);

        Assert.False(plan.IsDirectlyReachable);
        var step = Assert.Single(plan.ClearanceSteps);
        Assert.Equal(c21.Id, step.ContainerId);
        Assert.Equal(loc21.Id, step.SourceLocationId);
        Assert.Equal(buf14.Id, step.TargetBufferId);
    }

    [Fact]
    public async Task Move_CrossLayer_ClearsSourceLayerAndTargetLayerSeparately()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync(singleEntryRow2: false, bufferCapacity: 1, buffersPerLayer: 2);
        var version = (await ctx.Layouts.GetCurrentVersionAsync(
            (await ctx.Layouts.GetDefaultWarehouseAsync())!.Id))!;
        var cells = await ctx.Layouts.ListGridCellsAsync(version.Id);
        foreach (var layer in new[] { 1, 2 })
        {
            // 将 (2,2) 隔离为仅经 (2,1) 进入，同时保持 Row 3 缓冲位经 (2,1)-(3,1)-(3,2)-(3,3) 可达
            var cell22 = cells.Single(c => c.Layer == layer && c.Row == 2 && c.Column == 2);
            cell22.Update(GridCellKind.Location, GridDirection.West);
            var cell23 = cells.Single(c => c.Layer == layer && c.Row == 2 && c.Column == 3);
            cell23.Update(GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South);
            var cell12 = cells.Single(c => c.Layer == layer && c.Row == 1 && c.Column == 2);
            cell12.Update(GridCellKind.Aisle, GridDirection.East | GridDirection.West);
            var cell32 = cells.Single(c => c.Layer == layer && c.Row == 3 && c.Column == 2);
            cell32.Update(GridCellKind.Aisle, GridDirection.East | GridDirection.West);
        }
        await ctx.Db.SaveChangesAsync();

        var l1Loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var l1Loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var l2Loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L02"))!;
        var l2Loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L02"))!;

        var (item, cL1B) = await SeedOccupiedAsync(ctx, l1Loc21, "CTN-L1-21");
        await SeedOccupiedAsync(ctx, l1Loc22, "CTN-L1-22", item);
        var (_, cL2B) = await SeedOccupiedAsync(ctx, l2Loc21, "CTN-L2-21", item);

        var svc = CreateService(ctx);
        var plan = await svc.PlanForMoveAsync(l1Loc22, l2Loc22);

        Assert.False(plan.IsDirectlyReachable);
        Assert.Equal(2, plan.ClearanceSteps.Count);
        Assert.Equal(cL1B.Id, plan.ClearanceSteps[0].ContainerId);
        Assert.Equal(1, plan.ClearanceSteps[0].Layer);
        Assert.Equal(cL2B.Id, plan.ClearanceSteps[1].ContainerId);
        Assert.Equal(2, plan.ClearanceSteps[1].Layer);
    }

    [Fact]
    public async Task CanRestoreFromBuffer_ReturnsTrueWhenPathClear_AndFalseWhenBlocked()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var buf14 = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).Single();

        // 模拟 (2,2) 已被暂存到缓冲位 (1,4)，原库位已释放
        var (item, c22) = await SeedOccupiedAsync(ctx, loc22, "CTN-22");
        loc22.Release();
        c22.StageTo(buf14.Id, loc22.Id, parentTaskId: 100);
        await ctx.Db.SaveChangesAsync();

        var svc = CreateService(ctx);
        Assert.True(await svc.CanRestoreFromBufferAsync(buf14.Id, loc22));

        // 通过 extraBlocked 模拟 (2,1) 被占用，此时无法无阻挡恢复到 (2,2)
        Assert.False(await svc.CanRestoreFromBufferAsync(
            buf14.Id,
            loc22,
            new HashSet<long> { loc21.Id }));

        // 实际占用 (2,1) 后也应返回 false
        await SeedOccupiedAsync(ctx, loc21, "CTN-21", item);
        Assert.False(await svc.CanRestoreFromBufferAsync(buf14.Id, loc22));
    }

    [Fact]
    public async Task Move_SameLayer_BlockerInFrontOfSource_ClearsFrontBlockerOnly()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var (item, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);
        var buf14 = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).Single();
        var svc = CreateService(ctx);

        var plan = await svc.PlanForMoveAsync(loc22, loc23);

        Assert.False(plan.IsDirectlyReachable);
        var step = Assert.Single(plan.ClearanceSteps);
        Assert.Equal(c21.Id, step.ContainerId);
        Assert.Equal(buf14.Id, step.TargetBufferId);
    }

    [Fact]
    public async Task Move_SameLocation_ThrowsDomainException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync();
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var svc = CreateService(ctx);

        await Assert.ThrowsAsync<DomainException>(() => svc.PlanForMoveAsync(loc21, loc21));
    }

    [Fact]
    public async Task UninitializedWarehouse_ThrowsDomainException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var loc = new Location("R1-C01-L01", 1, 1, 1);
        var svc = CreateService(ctx);

        await Assert.ThrowsAsync<DomainException>(() => svc.PlanForInboundOrOutboundAsync(loc));
    }

    [Fact]
    public void LocationCode_Format_FollowsStandardPattern()
    {
        Assert.Equal("R1-C05-L03", WcsDemo.Wms.Grid.LocationCode.Format(1, 5, 3));
    }
}
