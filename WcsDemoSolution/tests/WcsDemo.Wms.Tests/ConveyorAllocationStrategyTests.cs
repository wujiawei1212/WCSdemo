using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemo.Wms.Tests.TestDoubles;

namespace WcsDemo.Wms.Tests;

/// <summary>输送线自动分配策略单元测试。</summary>
public sealed class ConveyorAllocationStrategyTests
{
    /// <summary>
    /// 初始化 3×4×2 双输送线双提升机布局：
    /// Row 1: (1,1)HoistAccess[LIFT-01] - (1,2)Aisle - (1,3)ChargingStation - (1,4)HoistAccess[LIFT-02]
    /// Row 2: (2,1..4) Location
    /// Row 3: Layer1: (3,1)Conveyor[CONVEYOR-01] - (3,2)Aisle - (3,3)Aisle - (3,4)Conveyor[CONVEYOR-02]
    ///        Layer2: (3,1..4) Aisle
    /// </summary>
    private static async Task<long> SeedTwoConveyorLayoutAsync(
        InMemoryWmsTestContext ctx,
        int layers = 2,
        bool includeConveyors = true,
        bool includeLifts = true,
        bool isolateConveyor02 = false,
        string conveyor1Id = "CONVEYOR-01",
        string conveyor2Id = "CONVEYOR-02")
    {
        var warehouse = new Warehouse("双口测试仓", 3, 4, layers);
        await ctx.Layouts.AddWarehouseAsync(warehouse);
        await ctx.Db.SaveChangesAsync();

        var version = new LayoutVersion(warehouse.Id, 1, """{"version":1}""");
        await ctx.Layouts.AddVersionAsync(version);
        await ctx.Db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>();
        var locations = new List<Location>();

        for (var layer = 1; layer <= layers; layer++)
        {
            cells.Add(new GridCell(version.Id, layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(version.Id, layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 1, 4, GridCellKind.HoistAccess, GridDirection.South | GridDirection.West));

            cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Location,
                layer == 1 && isolateConveyor02
                    ? GridDirection.North | GridDirection.West
                    : GridDirection.North | GridDirection.South | GridDirection.West));

            cells.Add(new GridCell(
                version.Id,
                layer,
                3,
                1,
                layer == 1 && includeConveyors ? GridCellKind.Conveyor : GridCellKind.Aisle,
                GridDirection.North | GridDirection.East));
            cells.Add(new GridCell(version.Id, layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 3, GridCellKind.Aisle,
                layer == 1 && isolateConveyor02
                    ? GridDirection.North | GridDirection.West
                    : GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(
                version.Id,
                layer,
                3,
                4,
                layer == 1 && includeConveyors ? GridCellKind.Conveyor : GridCellKind.Aisle,
                layer == 1 && isolateConveyor02
                    ? GridDirection.None
                    : GridDirection.North | GridDirection.West));

            for (var col = 1; col <= 4; col++)
                locations.Add(new Location($"R2-C{col:D2}-L{layer:D2}", 2, col, layer));
        }

        var devices = new List<DeviceInstance>
        {
            new(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 2, 1, 85),
        };
        if (includeConveyors)
        {
            devices.Add(new DeviceInstance(version.Id, conveyor1Id, DeviceKind.Conveyor, 5201, 3, 1, 1));
            devices.Add(new DeviceInstance(version.Id, conveyor2Id, DeviceKind.Conveyor, 5202, 3, 4, 1));
        }
        if (includeLifts)
        {
            devices.Add(new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1));
            devices.Add(new DeviceInstance(version.Id, "LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1));
        }

        await ctx.Layouts.AddGridCellsAsync(cells);
        await ctx.Layouts.AddDeviceInstancesAsync(devices);
        await ctx.Locations.AddRangeAsync(locations);
        await ctx.Db.SaveChangesAsync();
        return version.Id;
    }

    [Fact]
    public async Task AllocateForOutboundAsync_ThrowsDomainException_WhenNoPublishedLayout()
    {
        await using var ctx = new InMemoryWmsTestContext();
        IConveyorAllocationStrategy strategy = new DefaultConveyorAllocationStrategy(ctx.Layouts, ctx.Tasks);
        var loc = new Location("R2-C01-L01", 2, 1, 1);

        var ex = await Assert.ThrowsAsync<DomainException>(() => strategy.AllocateForOutboundAsync(loc));
        Assert.Contains("未配置输送线", ex.Message);
    }

    [Fact]
    public async Task AllocateForOutboundAsync_ThrowsDomainException_WhenNoConveyorConfigured()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await SeedTwoConveyorLayoutAsync(ctx, includeConveyors: false);

        IConveyorAllocationStrategy strategy = new DefaultConveyorAllocationStrategy(ctx.Layouts, ctx.Tasks);
        var loc = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;

        var ex = await Assert.ThrowsAsync<DomainException>(() => strategy.AllocateForOutboundAsync(loc));
        Assert.Contains("未配置输送线", ex.Message);
    }

    [Fact]
    public async Task AllocateForOutboundAsync_SameLayer_PrefersCloserConveyor_WhenLoadEqual()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await SeedTwoConveyorLayoutAsync(ctx);

        IConveyorAllocationStrategy strategy = new DefaultConveyorAllocationStrategy(ctx.Layouts, ctx.Tasks);
        var leftLoc = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var rightLoc = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;

        var nearLeft = await strategy.AllocateForOutboundAsync(leftLoc);
        var nearRight = await strategy.AllocateForOutboundAsync(rightLoc);

        Assert.Equal("CONVEYOR-01", nearLeft.DeviceId);
        Assert.Equal("CONVEYOR-02", nearRight.DeviceId);
    }

    [Fact]
    public async Task AllocateForOutboundAsync_PrefersLowerLoadConveyor_AcrossActiveStatusesAndBatchCounts()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await SeedTwoConveyorLayoutAsync(ctx);

        // 给 CONVEYOR-01 写入 1 个 Queued 入库任务 + 1 个 Executing 出库任务 + 1 个 WaitingPickup 出库任务（总活跃负载 = 3）
        var queuedIn = new TransferTask("TSK-Q1", TransferTaskType.Inbound, 50, "conveyor-01", "R2-C01-L01");
        var execOut = new TransferTask("TSK-E1", TransferTaskType.Outbound, 60, "R2-C02-L01", "CONVEYOR-01");
        execOut.Start();
        var waitOut = new TransferTask("TSK-W1", TransferTaskType.Outbound, 60, "R2-C03-L01", "CONVEYOR-01");
        waitOut.Start();
        waitOut.MarkWaitingPickup();

        // 给 CONVEYOR-02 写入已完成与失败任务（不计入活跃负载）+ 2 个排队任务（总活跃负载 = 2）
        var completedOut = new TransferTask("TSK-C1", TransferTaskType.Outbound, 60, "R2-C04-L01", "CONVEYOR-02");
        completedOut.Start();
        completedOut.Complete();
        var failedIn = new TransferTask("TSK-F1", TransferTaskType.Inbound, 50, "CONVEYOR-02", "R2-C04-L01");
        failedIn.Fail("ERR");
        var queuedOut1 = new TransferTask("TSK-Q2", TransferTaskType.Outbound, 60, "R2-C04-L01", "CONVEYOR-02");
        var queuedOut2 = new TransferTask("TSK-Q3", TransferTaskType.Outbound, 60, "R2-C03-L01", "CONVEYOR-02");

        await ctx.Tasks.AddAsync(queuedIn);
        await ctx.Tasks.AddAsync(execOut);
        await ctx.Tasks.AddAsync(waitOut);
        await ctx.Tasks.AddAsync(completedOut);
        await ctx.Tasks.AddAsync(failedIn);
        await ctx.Tasks.AddAsync(queuedOut1);
        await ctx.Tasks.AddAsync(queuedOut2);
        await ctx.Db.SaveChangesAsync();

        IConveyorAllocationStrategy strategy = new DefaultConveyorAllocationStrategy(ctx.Layouts, ctx.Tasks);
        var leftLoc = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;

        // 即使 leftLoc 离 CONVEYOR-01 更近，但 CONVEYOR-02 活跃负载更低（2 < 3），应优先 CONVEYOR-02
        var chosenWithoutBatch = await strategy.AllocateForOutboundAsync(leftLoc);
        Assert.Equal("CONVEYOR-02", chosenWithoutBatch.DeviceId);

        // 若批内已给 CONVEYOR-02 预分配 1 个（负载 2+1=3 == 3），负载打平则按距离选更近的 CONVEYOR-01
        var batchCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["CONVEYOR-02"] = 1,
        };
        var chosenWithBatch = await strategy.AllocateForOutboundAsync(leftLoc, batchCounts);
        Assert.Equal("CONVEYOR-01", chosenWithBatch.DeviceId);
    }

    [Fact]
    public async Task AllocateForOutboundAsync_CrossLayer_PairsHoistByRowColumn_AndPicksShortestTotalDistance()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await SeedTwoConveyorLayoutAsync(ctx, layers: 2);

        IConveyorAllocationStrategy strategy = new DefaultConveyorAllocationStrategy(ctx.Layouts, ctx.Tasks);
        var layer2Left = (await ctx.Locations.GetByCodeAsync("R2-C01-L02"))!;
        var layer2Right = (await ctx.Locations.GetByCodeAsync("R2-C04-L02"))!;

        // R2-C01-L02 -> LIFT-01(1,1) = 1 步，L1(1,1) -> CONVEYOR-01(3,1) = 2 步，总 3 步（vs CONVEYOR-02 总 6 步）
        var chosenForLeft = await strategy.AllocateForOutboundAsync(layer2Left);
        Assert.Equal("CONVEYOR-01", chosenForLeft.DeviceId);

        // R2-C04-L02 -> LIFT-02(1,4) = 1 步，L1(1,4) -> CONVEYOR-02(3,4) = 2 步，总 3 步（vs CONVEYOR-01 总 6 步）
        var chosenForRight = await strategy.AllocateForOutboundAsync(layer2Right);
        Assert.Equal("CONVEYOR-02", chosenForRight.DeviceId);
    }

    [Fact]
    public async Task AllocateForOutboundAsync_BreaksTieByDeviceIdLexicographically()
    {
        // 故意先注册 CONVEYOR-Z 再注册 CONVEYOR-A，放在严格对称位置 (1,1) 与 (1,3)，源库位在 (1,2)
        await using var symCtx = new InMemoryWmsTestContext();
        var wh = new Warehouse("对称测试仓", 2, 3, 1);
        await symCtx.Layouts.AddWarehouseAsync(wh);
        await symCtx.Db.SaveChangesAsync();
        var ver = new LayoutVersion(wh.Id, 1, "{}");
        await symCtx.Layouts.AddVersionAsync(ver);
        await symCtx.Db.SaveChangesAsync();
        wh.SetCurrentVersion(1);

        await symCtx.Layouts.AddGridCellsAsync(
        [
            new GridCell(ver.Id, 1, 1, 1, GridCellKind.Conveyor, GridDirection.East),
            new GridCell(ver.Id, 1, 1, 2, GridCellKind.Location, GridDirection.East | GridDirection.West),
            new GridCell(ver.Id, 1, 1, 3, GridCellKind.Conveyor, GridDirection.West),
            new GridCell(ver.Id, 1, 2, 1, GridCellKind.Aisle, GridDirection.East),
            new GridCell(ver.Id, 1, 2, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new GridCell(ver.Id, 1, 2, 3, GridCellKind.Aisle, GridDirection.West),
        ]);
        await symCtx.Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(ver.Id, "CONVEYOR-Z", DeviceKind.Conveyor, 5201, 1, 1, 1),
            new DeviceInstance(ver.Id, "CONVEYOR-A", DeviceKind.Conveyor, 5202, 1, 3, 1),
        ]);
        var centerLoc = new Location("R1-C02-L01", 1, 2, 1);
        await symCtx.Locations.AddRangeAsync([centerLoc]);
        await symCtx.Db.SaveChangesAsync();

        IConveyorAllocationStrategy strategy = new DefaultConveyorAllocationStrategy(symCtx.Layouts, symCtx.Tasks);
        var chosen = await strategy.AllocateForOutboundAsync(centerLoc);
        Assert.Equal("CONVEYOR-A", chosen.DeviceId);
    }

    [Fact]
    public async Task AllocateForOutboundAsync_SkipsUnreachableConveyor_AndThrowsWhenNoneReachable()
    {
        // 场景 1：CONVEYOR-02 孤立不可达，即使距离更近也应过滤并选择可达的 CONVEYOR-01
        await using (var ctxPartial = new InMemoryWmsTestContext())
        {
            await SeedTwoConveyorLayoutAsync(ctxPartial, layers: 1, isolateConveyor02: true);
            IConveyorAllocationStrategy strategy = new DefaultConveyorAllocationStrategy(ctxPartial.Layouts, ctxPartial.Tasks);
            var rightLoc = (await ctxPartial.Locations.GetByCodeAsync("R2-C04-L01"))!;

            var chosen = await strategy.AllocateForOutboundAsync(rightLoc);
            Assert.Equal("CONVEYOR-01", chosen.DeviceId);
        }

        // 场景 2：2 层源库位在无提升机设备上时跨层不可达，抛 DomainException
        await using (var ctxUnreachable = new InMemoryWmsTestContext())
        {
            await SeedTwoConveyorLayoutAsync(ctxUnreachable, layers: 2, includeLifts: false);
            IConveyorAllocationStrategy strategy = new DefaultConveyorAllocationStrategy(ctxUnreachable.Layouts, ctxUnreachable.Tasks);
            var layer2Loc = (await ctxUnreachable.Locations.GetByCodeAsync("R2-C01-L02"))!;

            var ex = await Assert.ThrowsAsync<DomainException>(() => strategy.AllocateForOutboundAsync(layer2Loc));
            Assert.Contains("无可达", ex.Message);
        }
    }
}
