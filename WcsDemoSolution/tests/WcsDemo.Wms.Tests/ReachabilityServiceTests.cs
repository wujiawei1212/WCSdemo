using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Grid;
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
        Assert.Equal("R1-C05-L03", LocationCode.Format(1, 5, 3));
    }

    /// <summary>
    /// 构造 3×4×1 无提升机边界输送线布局：
    /// Row 1: (1,1)Aisle - (1,2)Aisle - (1,3)ChargingStation - (1,4)Aisle（不连 Row 2）
    /// Row 2: (2,1)Location 仅南连 (3,1)，向东串联 (2,2)-(2,3)-(2,4)
    /// Row 3: (3,1)Conveyor - (3,2)Aisle - (3,3)Aisle - (3,4)Buffer
    /// </summary>
    private static async Task<long> SeedSingleLayerConveyorWithoutLiftAsync(InMemoryWmsTestContext ctx)
    {
        var warehouse = new Warehouse("单层无提升机仓", 3, 4, 1);
        await ctx.Layouts.AddWarehouseAsync(warehouse);
        await ctx.Db.SaveChangesAsync();

        var version = new LayoutVersion(warehouse.Id, 1, """{"version":1}""");
        await ctx.Layouts.AddVersionAsync(version);
        await ctx.Db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>
        {
            new(version.Id, 1, 1, 1, GridCellKind.Aisle, GridDirection.East),
            new(version.Id, 1, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 1, 4, GridCellKind.Aisle, GridDirection.South | GridDirection.West),

            new(version.Id, 1, 2, 1, GridCellKind.Location, GridDirection.South | GridDirection.East),
            new(version.Id, 1, 2, 2, GridCellKind.Location, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 2, 3, GridCellKind.Location, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.West),

            new(version.Id, 1, 3, 1, GridCellKind.Conveyor, GridDirection.North | GridDirection.East),
            new(version.Id, 1, 3, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 3, 3, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 3, 4, GridCellKind.Buffer, GridDirection.West),
        };
        // 将 (2,4) 与 (1,4) 断开，使 Row 2 严格形成单口盲巷 (3,1)->(2,1)->(2,2)->(2,3)->(2,4)
        cells[3].Update(GridCellKind.Aisle, GridDirection.West);
        cells[7].Update(GridCellKind.Location, GridDirection.West);

        var locations = new List<Location>();
        for (var col = 1; col <= 4; col++)
            locations.Add(new Location($"R2-C{col:D2}-L01", 2, col, 1));

        await ctx.Layouts.AddGridCellsAsync(cells);
        await ctx.Layouts.AddChargingStationsAsync([new ChargingStation(version.Id, "CHG-L1-R1-C3", 1, 1, 3)]);
        await ctx.Layouts.AddBufferPositionsAsync([new BufferPosition(version.Id, "BUF-L1-R3-C4", 1, 3, 4, 1)]);
        await ctx.Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 3, 2, 1, 90),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
        ]);
        await ctx.Locations.AddRangeAsync(locations);
        await ctx.Db.SaveChangesAsync();
        return version.Id;
    }

    /// <summary>
    /// 构造 3×4×2 跨层输送线瓶颈布局：
    /// 第 1 层：输送线 (3,1) 到达提升机井道口 (1,1) 必经 (2,1) 库位；缓冲位在 (3,4)，可通过 (3,1)-(3,2)-(3,3)-(3,4) 到达；
    /// 第 2 层：井道口 (1,1) 到达 (2,2) 必经 (2,1) 库位；缓冲位在 (1,4)，可通过 (1,1)-(1,2)-(1,3)-(1,4) 到达。
    /// </summary>
    private static async Task<long> SeedCrossLayerConveyorBottleneckLayoutAsync(
        InMemoryWmsTestContext ctx,
        bool includeHoistAccess = true)
    {
        var warehouse = new Warehouse("跨层输送线仓", 3, 4, 2);
        await ctx.Layouts.AddWarehouseAsync(warehouse);
        await ctx.Db.SaveChangesAsync();

        var version = new LayoutVersion(warehouse.Id, 1, """{"version":1}""");
        await ctx.Layouts.AddVersionAsync(version);
        await ctx.Db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var hoistKind = includeHoistAccess ? GridCellKind.HoistAccess : GridCellKind.Aisle;
        var cells = new List<GridCell>
        {
            // Layer 1：Row 1 仅通过 (1,1)-(2,1)-(3,1) 与 Row 3 连通
            new(version.Id, 1, 1, 1, hoistKind, GridDirection.East | GridDirection.South),
            new(version.Id, 1, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 1, 4, GridCellKind.Aisle, GridDirection.West),

            new(version.Id, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.East),
            new(version.Id, 1, 2, 2, GridCellKind.Location, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 2, 3, GridCellKind.Location, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 2, 4, GridCellKind.Location, GridDirection.West),

            new(version.Id, 1, 3, 1, GridCellKind.Conveyor, GridDirection.North | GridDirection.East),
            new(version.Id, 1, 3, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 3, 3, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 3, 4, GridCellKind.Buffer, GridDirection.West),

            // Layer 2：井道口 (1,1) -> (2,1) -> (2,2)，缓冲位在 (3,4)（经 Row 3 非井道过道到达）
            new(version.Id, 2, 1, 1, hoistKind, GridDirection.East | GridDirection.South),
            new(version.Id, 2, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 2, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.West),
            new(version.Id, 2, 1, 4, GridCellKind.Aisle, GridDirection.West),

            new(version.Id, 2, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.East),
            new(version.Id, 2, 2, 2, GridCellKind.Location, GridDirection.East | GridDirection.West),
            new(version.Id, 2, 2, 3, GridCellKind.Location, GridDirection.East | GridDirection.West),
            new(version.Id, 2, 2, 4, GridCellKind.Location, GridDirection.West),

            new(version.Id, 2, 3, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.East),
            new(version.Id, 2, 3, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 2, 3, 3, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(version.Id, 2, 3, 4, GridCellKind.Buffer, GridDirection.West),
        };

        var locations = new List<Location>();
        for (var layer = 1; layer <= 2; layer++)
        {
            for (var col = 1; col <= 4; col++)
                locations.Add(new Location($"R2-C{col:D2}-L{layer:D2}", 2, col, layer));
        }

        await ctx.Layouts.AddGridCellsAsync(cells);
        await ctx.Layouts.AddChargingStationsAsync(
        [
            new ChargingStation(version.Id, "CHG-L1-R1-C3", 1, 1, 3),
            new ChargingStation(version.Id, "CHG-L2-R1-C3", 2, 1, 3),
        ]);
        await ctx.Layouts.AddBufferPositionsAsync(
        [
            new BufferPosition(version.Id, "BUF-L1-R3-C4", 1, 3, 4, 1),
            new BufferPosition(version.Id, "BUF-L2-R3-C4", 2, 3, 4, 1),
        ]);

        var devices = new List<DeviceInstance>
        {
            new(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 3, 2, 1, 90),
            new(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
        };
        if (includeHoistAccess)
            devices.Add(new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1));

        await ctx.Layouts.AddDeviceInstancesAsync(devices);
        await ctx.Locations.AddRangeAsync(locations);
        await ctx.Db.SaveChangesAsync();
        return version.Id;
    }

    [Fact]
    public async Task WmsGridGraph_ConveyorHelpers_ReturnExpectedCoordsAndMembership()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await SeedCrossLayerConveyorBottleneckLayoutAsync(ctx);
        var warehouse = (await ctx.Layouts.GetDefaultWarehouseAsync())!;
        var cells = await ctx.Layouts.ListGridCellsAsync(versionId);
        var buffers = await ctx.Layouts.ListBufferPositionsAsync(versionId);
        var locs = await ctx.Locations.ListAllAsync();

        var graph = WmsGridGraph.Build(warehouse, cells, locs, buffers);

        var layer1Conveyors = graph.GetConveyorCoords(1);
        Assert.Equal([new GridCoord(1, 3, 1)], layer1Conveyors);
        Assert.Empty(graph.GetConveyorCoords(2));
        Assert.Equal([new GridCoord(1, 3, 1)], graph.GetAllConveyorCoords());
        Assert.True(graph.IsConveyorCell(new GridCoord(1, 3, 1)));
        Assert.False(graph.IsConveyorCell(new GridCoord(1, 1, 1)));
    }

    [Fact]
    public async Task Inbound_SameLayerConveyorWithoutLift_PlansClearanceFromConveyor()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await SeedSingleLayerConveyorWithoutLiftAsync(ctx);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var convCoord = new GridCoord(1, 3, 1);
        var svc = CreateService(ctx);

        // 无阻挡时直达
        Assert.True(await svc.IsLocationDirectlyReachableForInboundAsync(loc22, convCoord));
        var directPlan = await svc.PlanForInboundOrOutboundAsync(loc22, conveyorCoord: convCoord);
        Assert.True(directPlan.IsDirectlyReachable);
        Assert.Empty(directPlan.ClearanceSteps);

        // (2,1) 有货阻挡后，从输送线 (3,1) 出发完成清障，无需任何提升机井道口
        var (_, c21) = await SeedOccupiedAsync(ctx, loc21, "CTN-L1-21");
        var buf = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).Single();

        Assert.False(await svc.IsLocationDirectlyReachableForInboundAsync(loc22, convCoord));
        var clearancePlan = await svc.PlanForInboundOrOutboundAsync(loc22, conveyorCoord: convCoord);
        Assert.False(clearancePlan.IsDirectlyReachable);
        var step = Assert.Single(clearancePlan.ClearanceSteps);
        Assert.Equal(c21.Id, step.ContainerId);
        Assert.Equal(loc21.Id, step.SourceLocationId);
        Assert.Equal(buf.Id, step.TargetBufferId);
        Assert.Equal(1, step.Layer);
    }

    [Fact]
    public async Task Inbound_CrossLayerConveyor_PlansClearanceOnBothLayers()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await SeedCrossLayerConveyorBottleneckLayoutAsync(ctx);
        var l1Loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var l2Loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L02"))!;
        var l2Loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L02"))!;

        var (item, cL1) = await SeedOccupiedAsync(ctx, l1Loc21, "CTN-L1-BLK");
        var (_, cL2) = await SeedOccupiedAsync(ctx, l2Loc21, "CTN-L2-BLK", item);

        var buffers = await ctx.Layouts.ListBufferPositionsAsync(versionId);
        var l1Buf = buffers.Single(b => b.Layer == 1);
        var l2Buf = buffers.Single(b => b.Layer == 2);
        var convCoord = new GridCoord(1, 3, 1);
        var svc = CreateService(ctx);

        Assert.False(await svc.IsLocationDirectlyReachableForInboundAsync(l2Loc22, convCoord));

        var plan = await svc.PlanForInboundOrOutboundAsync(l2Loc22, conveyorCoord: convCoord);

        Assert.False(plan.IsDirectlyReachable);
        Assert.Equal(2, plan.ClearanceSteps.Count);
        Assert.Equal(1, plan.ClearanceSteps[0].Layer);
        Assert.Equal(cL1.Id, plan.ClearanceSteps[0].ContainerId);
        Assert.Equal(l1Buf.Id, plan.ClearanceSteps[0].TargetBufferId);
        Assert.Equal(2, plan.ClearanceSteps[1].Layer);
        Assert.Equal(cL2.Id, plan.ClearanceSteps[1].ContainerId);
        Assert.Equal(l2Buf.Id, plan.ClearanceSteps[1].TargetBufferId);
    }

    [Fact]
    public async Task Inbound_CrossLayerConveyor_DirectReachableRequiresBothSegmentsClear()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await SeedCrossLayerConveyorBottleneckLayoutAsync(ctx);
        var l1Loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var l2Loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L02"))!;
        var convCoord = new GridCoord(1, 3, 1);
        var svc = CreateService(ctx);

        // 两段均畅通 → 直达
        Assert.True(await svc.IsLocationDirectlyReachableForInboundAsync(l2Loc22, convCoord));

        // 仅阻挡第 1 层输送线至井道口路径，第 2 层完全畅通 → 必须返回 false
        await SeedOccupiedAsync(ctx, l1Loc21, "CTN-L1-ONLY");
        Assert.False(await svc.IsLocationDirectlyReachableForInboundAsync(l2Loc22, convCoord));
    }

    [Fact]
    public async Task Inbound_CrossLayerConveyor_MissingHoistAccess_ThrowsDomainException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await SeedCrossLayerConveyorBottleneckLayoutAsync(ctx, includeHoistAccess: false);
        var l2Loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L02"))!;
        var convCoord = new GridCoord(1, 3, 1);
        var svc = CreateService(ctx);

        Assert.False(await svc.IsLocationDirectlyReachableForInboundAsync(l2Loc22, convCoord));
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            svc.PlanForInboundOrOutboundAsync(l2Loc22, conveyorCoord: convCoord));
        Assert.Contains("跨层出入库缺少提升机井道口", ex.Message);
    }

    [Fact]
    public async Task Inbound_BatchPlanning_SupportsPerTargetConveyorCoords()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await SeedCrossLayerConveyorBottleneckLayoutAsync(ctx);
        var l1Loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var l2Loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L02"))!;
        var convCoord = new GridCoord(1, 3, 1);
        var svc = CreateService(ctx);

        // 先规划 l2Loc22（畅通），再规划 l1Loc21（畅通）；按目标逐一传入输送线坐标
        var plans = await svc.PlanBatchForInboundOrOutboundAsync(
            [l2Loc22, l1Loc21],
            conveyorCoords: [convCoord, convCoord]);

        Assert.Equal(2, plans.Count);
        Assert.True(plans[0].IsDirectlyReachable);
        Assert.True(plans[1].IsDirectlyReachable);
    }

    [Fact]
    public async Task LocationAllocationStrategy_WithSourceConveyor_PrefersSameLayerCloserAndChecksReachability()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await SeedCrossLayerConveyorBottleneckLayoutAsync(ctx);
        var item = new Item("SKU-CONV", "输送线入库物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var reachability = CreateService(ctx);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);
        var locationService = new LocationService(
            ctx.Locations, strategy, ctx.Containers, ctx.Items, ctx.Transactions, ctx.Tasks, ctx.OperationLogs, ctx.UnitOfWork);
        var convCoord = new GridCoord(1, 3, 1);

        // 无同 SKU 时，从 (1,3,1) 输送线入库应优先同层且距离最近的 R2-C01-L01
        var first = await locationService.AllocateForInboundAsync(item.Id, sourceConveyorCoord: convCoord);
        Assert.NotNull(first);
        Assert.Equal("R2-C01-L01", first!.Code);

        // 占用 R2-C01-L01 后，整层与跨层都受其阻挡但可清障回退；验证透传 sourceConveyorCoord 不报错并返回下一候选
        await SeedOccupiedAsync(ctx, first, "CTN-OCC", item);
        var second = await strategy.AllocateAsync(item.Id, sourceConveyorCoord: convCoord);
        Assert.NotNull(second);
        Assert.Equal("R2-C02-L01", second!.Code);
    }

    [Fact]
    public async Task Inbound_CrossLayerConveyor_TwoMismatchedLifts_DoesNotStitchDifferentShafts()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var warehouse = new Warehouse("双井道割裂测试仓", 3, 4, 2);
        await ctx.Layouts.AddWarehouseAsync(warehouse);
        await ctx.Db.SaveChangesAsync();

        var version = new LayoutVersion(warehouse.Id, 1, """{"version":1}""");
        await ctx.Layouts.AddVersionAsync(version);
        await ctx.Db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        // Lift A 在 (1,1)，Lift B 在 (1,4)，Conveyor 在 (1,3,1)
        // Layer 1：Conveyor (3,1) 仅连通 Lift A (1,1)，与 Lift B (1,4) 拓扑断开
        // Layer 2：目标库位 (2,4) 仅连通 Lift B (1,4)，与 Lift A (1,1) 拓扑断开
        var cells = new List<GridCell>
        {
            // Layer 1（左区 C1-C2，右区 C3-C4，两者断开）
            new(version.Id, 1, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South),
            new(version.Id, 1, 1, 2, GridCellKind.ChargingStation, GridDirection.West | GridDirection.South),
            new(version.Id, 1, 1, 3, GridCellKind.Aisle, GridDirection.East | GridDirection.South),
            new(version.Id, 1, 1, 4, GridCellKind.HoistAccess, GridDirection.West | GridDirection.South),

            new(version.Id, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South),
            new(version.Id, 1, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.West | GridDirection.South),
            new(version.Id, 1, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South),
            new(version.Id, 1, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.West | GridDirection.South),

            new(version.Id, 1, 3, 1, GridCellKind.Conveyor, GridDirection.North | GridDirection.East),
            new(version.Id, 1, 3, 2, GridCellKind.Buffer, GridDirection.North | GridDirection.West),
            new(version.Id, 1, 3, 3, GridCellKind.Aisle, GridDirection.North | GridDirection.East),
            new(version.Id, 1, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West),

            // Layer 2（左区 C1-C2 含 Lift A，右区 C3-C4 含 Lift B 与目标库位 R2-C04-L02，两者断开）
            new(version.Id, 2, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South),
            new(version.Id, 2, 1, 2, GridCellKind.ChargingStation, GridDirection.West | GridDirection.South),
            new(version.Id, 2, 1, 3, GridCellKind.Buffer, GridDirection.East | GridDirection.South),
            new(version.Id, 2, 1, 4, GridCellKind.HoistAccess, GridDirection.West | GridDirection.South),

            new(version.Id, 2, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South),
            new(version.Id, 2, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.West | GridDirection.South),
            new(version.Id, 2, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South),
            new(version.Id, 2, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.West | GridDirection.South),

            new(version.Id, 2, 3, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.East),
            new(version.Id, 2, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.West),
            new(version.Id, 2, 3, 3, GridCellKind.Aisle, GridDirection.North | GridDirection.East),
            new(version.Id, 2, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West),
        };

        var locations = new List<Location>();
        for (var layer = 1; layer <= 2; layer++)
        {
            for (var col = 1; col <= 4; col++)
                locations.Add(new Location($"R2-C{col:D2}-L{layer:D2}", 2, col, layer));
        }

        await ctx.Layouts.AddGridCellsAsync(cells);
        await ctx.Layouts.AddChargingStationsAsync(
        [
            new ChargingStation(version.Id, "CHG-L1-R1-C2", 1, 1, 2),
            new ChargingStation(version.Id, "CHG-L2-R1-C2", 2, 1, 2),
        ]);
        await ctx.Layouts.AddBufferPositionsAsync(
        [
            new BufferPosition(version.Id, "BUF-L1-R3-C2", 1, 3, 2, 1),
            new BufferPosition(version.Id, "BUF-L2-R1-C3", 2, 1, 3, 1),
        ]);
        await ctx.Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 3, 1, 1, 90),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
            new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            new DeviceInstance(version.Id, "LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1),
        ]);
        await ctx.Locations.AddRangeAsync(locations);
        await ctx.Db.SaveChangesAsync();

        var l2Loc24 = (await ctx.Locations.GetByCodeAsync("R2-C04-L02"))!;
        var convCoord = new GridCoord(1, 3, 1);
        var svc = CreateService(ctx);

        // 绝不能错误拼接 Lift A（第 1 层可达）与 Lift B（第 2 层可达）
        Assert.False(await svc.IsLocationDirectlyReachableForInboundAsync(l2Loc24, convCoord));
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            svc.PlanForInboundOrOutboundAsync(l2Loc24, conveyorCoord: convCoord));
        Assert.Contains("跨层出入库缺少可用的贯通提升机井道口", ex.Message);
    }

    [Fact]
    public async Task SameLayerReachability_DoesNotTraverseThroughHoistAccess()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var warehouse = new Warehouse("同层禁借道井道测试仓", 2, 4, 1);
        await ctx.Layouts.AddWarehouseAsync(warehouse);
        await ctx.Db.SaveChangesAsync();

        var version = new LayoutVersion(warehouse.Id, 1, """{"version":1}""");
        await ctx.Layouts.AddVersionAsync(version);
        await ctx.Db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        // 1 层布局：
        // Row 1: (1,1)Conveyor - (1,2)HoistAccess - (1,3)Location(目标) - (1,4)Buffer
        // Row 2: (2,1)Location(源) - (2,2)Location(阻挡) - (2,3)ChargingStation - (2,4)Aisle
        // 其中 Row 1 与 Row 2 仅在 C1 连接 ((1,1)-(2,1))，而 C2-C3 之间在 Row 1 必须经过 (1,2) HoistAccess，
        // 在 Row 2 经 (2,2) 断开与 (2,3) 的连接，使 (2,1) 到 (1,3)/(1,4) 只能通过同层横穿 (1,2) HoistAccess。
        var cells = new List<GridCell>
        {
            new(version.Id, 1, 1, 1, GridCellKind.Conveyor, GridDirection.East | GridDirection.South),
            new(version.Id, 1, 1, 2, GridCellKind.HoistAccess, GridDirection.West | GridDirection.East),
            new(version.Id, 1, 1, 3, GridCellKind.Location, GridDirection.West | GridDirection.East | GridDirection.South),
            new(version.Id, 1, 1, 4, GridCellKind.Buffer, GridDirection.West),

            new(version.Id, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East),
            new(version.Id, 1, 2, 2, GridCellKind.Location, GridDirection.West),
            new(version.Id, 1, 2, 3, GridCellKind.ChargingStation, GridDirection.North | GridDirection.East),
            new(version.Id, 1, 2, 4, GridCellKind.Aisle, GridDirection.West),
        };

        var loc13 = new Location("R1-C03-L01", 1, 3, 1);
        var loc21 = new Location("R2-C01-L01", 2, 1, 1);
        var loc22 = new Location("R2-C02-L01", 2, 2, 1);
        var buf14 = new BufferPosition(version.Id, "BUF-L1-R1-C4", 1, 1, 4, 1);

        await ctx.Layouts.AddGridCellsAsync(cells);
        await ctx.Layouts.AddChargingStationsAsync([new ChargingStation(version.Id, "CHG-L1", 1, 2, 3)]);
        await ctx.Layouts.AddBufferPositionsAsync([buf14]);
        await ctx.Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 90),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 1, 1, 1),
            new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 2, 1),
        ]);
        await ctx.Locations.AddRangeAsync([loc13, loc21, loc22]);
        await ctx.Db.SaveChangesAsync();

        var svc = CreateService(ctx);
        var convCoord = new GridCoord(1, 1, 1);

        // 1. 同层入库可达性不可借道 (1,2) HoistAccess 到达 (1,3)
        Assert.False(await svc.IsLocationDirectlyReachableForInboundAsync(loc13, convCoord));

        // 2. 同层移库 (2,1) -> (1,3) 不可借道 (1,2) HoistAccess
        await SeedOccupiedAsync(ctx, loc21, "CTN-SRC");
        var moveEx = await Assert.ThrowsAsync<DomainException>(() => svc.PlanForMoveAsync(loc21, loc13));
        Assert.Contains("拓扑不可达", moveEx.Message);

        // 3. 缓冲位恢复 (1,4) -> (2,1) 不可借道 (1,2) HoistAccess
        Assert.False(await svc.CanRestoreFromBufferAsync(buf14.Id, loc21));

        // 4. 同层清障（(2,1) 阻挡 (2,2)）不可借道 (1,2) HoistAccess 进入缓冲位 (1,4)
        var clearEx = await Assert.ThrowsAsync<DomainException>(() =>
            svc.PlanForInboundOrOutboundAsync(loc22, conveyorCoord: convCoord));
        Assert.Contains("可用缓冲位不足或通路受阻", clearEx.Message);
    }
}
