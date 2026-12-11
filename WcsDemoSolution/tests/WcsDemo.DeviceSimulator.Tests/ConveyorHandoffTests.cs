using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ConveyorHandoffTests
{
    private static readonly Position ConveyorPos = new(2, 1, 1);

    private static FaultInjector NoFaults() =>
        new(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);

    private static FaultInjector FaultOnFirstTask() =>
        new(new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 1 }, () => 1.0);

    private static SimulatorLayout CreateLayout() =>
        new(
            1,
            new WarehouseSpec(2, 2, 1),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1, Layer: 1, InitialBattery: 80),
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 2, Column: 1, Layer: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = new GridSpec
            {
                Cells =
                [
                    new GridCellSpec(1, 1, 1, GridCellType.ChargingStation, [GridDirection.East, GridDirection.South]),
                    new GridCellSpec(1, 1, 2, GridCellType.Location, [GridDirection.West, GridDirection.South]),
                    new GridCellSpec(1, 2, 1, GridCellType.Conveyor, [GridDirection.North, GridDirection.East]),
                    new GridCellSpec(1, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
                ],
            },
            Simulation = new SimulationParameters
            {
                TravelSecondsPerCell = 1.0,
                ForkSecondsPerOperation = 1.0,
                ConveyorSecondsPerSegment = 1.0,
                FaultInjection = new FaultInjectionOptions { RandomFailureRate = 0 },
            },
        };

    private static (SimulationWorld World, ConveyorSimulator Conveyor, ShuttleSimulator Shuttle) CreateWorld(
        FaultInjector? conveyorFault = null,
        FaultInjector? shuttleFault = null)
    {
        var layout = CreateLayout();
        var map = GridMapBuilder.Build(layout);
        var world = new SimulationWorld(map);
        var conveyor = new ConveyorSimulator(
            layout.Devices[1], layout.Simulation, conveyorFault ?? NoFaults(), world);
        var shuttle = new ShuttleSimulator(
            layout.Devices[0], map, layout.Simulation, shuttleFault ?? NoFaults(), world);
        world.Register(conveyor);
        world.Register(shuttle);
        return (world, conveyor, shuttle);
    }

    [Fact]
    public void InboundHandoff_ConveyorTransferThenShuttleFetch_UpdatesIsLoadedAndFlushesStatusOnTick()
    {
        var (world, conveyor, shuttle) = CreateWorld();
        Assert.Same(conveyor, world.FindConveyorAt(ConveyorPos));
        Assert.False(conveyor.IsLoaded);
        Assert.False(conveyor.Snapshot().IsLoaded);

        // 1. 输送线入库输送（from < to）
        var inResult = conveyor.HandleCommand("c-in", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));
        Assert.True(inResult.Accepted);

        var inEvents = conveyor.Tick(TimeSpan.FromSeconds(2));
        Assert.Contains(inEvents, e => e is TaskCompletedEvent);
        var loadedReport = Assert.Single(inEvents.OfType<DeviceStatusChangedEvent>());
        Assert.True(loadedReport.Status.IsLoaded);
        Assert.True(conveyor.IsLoaded);

        // 2. 穿梭车到输送线格取货（Fetch）
        var fetchResult = shuttle.HandleCommand("s-fetch", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 }));
        Assert.True(fetchResult.Accepted);

        var fetchEvents = shuttle.Tick(TimeSpan.FromSeconds(2));
        Assert.Contains(fetchEvents, e => e is TaskCompletedEvent);
        Assert.True(shuttle.IsLoaded);
        Assert.False(conveyor.IsLoaded);

        // 3. 输送线下一次 Tick 刷新脏标志并推送自身 StatusReport（保证走输送线专属 TCP 端口）
        var flushEvents = conveyor.Tick(TimeSpan.FromMilliseconds(50));
        var unloadedReport = Assert.Single(flushEvents.OfType<DeviceStatusChangedEvent>());
        Assert.Equal("CONVEYOR-01", unloadedReport.DeviceId);
        Assert.False(unloadedReport.Status.IsLoaded);

        // 脏标志已清空，后续 Tick 不重复推送
        Assert.Empty(conveyor.Tick(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public void OutboundHandoff_ShuttleStoreThenConveyorTransfer_UpdatesIsLoadedAndFlushesStatusOnTick()
    {
        var (_, conveyor, shuttle) = CreateWorld();

        // 穿梭车先在普通库位取货
        Assert.True(shuttle.HandleCommand("s-fetch-loc", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 1, column = 2 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(2)), e => e is TaskCompletedEvent);
        Assert.True(shuttle.IsLoaded);
        Assert.False(conveyor.IsLoaded);

        // 1. 穿梭车到输送线格放货（Store）
        var storeResult = shuttle.HandleCommand("s-store", DeviceCommands.Store,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 }));
        Assert.True(storeResult.Accepted);

        var storeEvents = shuttle.Tick(TimeSpan.FromSeconds(3));
        Assert.Contains(storeEvents, e => e is TaskCompletedEvent);
        Assert.False(shuttle.IsLoaded);
        Assert.True(conveyor.IsLoaded);

        // 2. 输送线下一次 Tick 推送有货 StatusReport
        var flushEvents = conveyor.Tick(TimeSpan.FromMilliseconds(50));
        var loadedReport = Assert.Single(flushEvents.OfType<DeviceStatusChangedEvent>());
        Assert.Equal("CONVEYOR-01", loadedReport.DeviceId);
        Assert.True(loadedReport.Status.IsLoaded);

        // 3. 输送线出库输送（from > to）
        var outResult = conveyor.HandleCommand("c-out", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 3, to = 1 }));
        Assert.True(outResult.Accepted);

        var outEvents = conveyor.Tick(TimeSpan.FromSeconds(2));
        Assert.Contains(outEvents, e => e is TaskCompletedEvent);
        var emptyReport = Assert.Single(outEvents.OfType<DeviceStatusChangedEvent>());
        Assert.False(emptyReport.Status.IsLoaded);
        Assert.False(conveyor.IsLoaded);
    }

    [Fact]
    public void Conveyor_RejectsInboundWhenOccupied_AndOutboundWhenEmpty()
    {
        var (_, conveyor, _) = CreateWorld();

        // 空载时拒绝出库输送
        var emptyOut = conveyor.HandleCommand("c-out", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 3, to = 1 }));
        Assert.False(emptyOut.Accepted);
        Assert.Equal("CONVEYOR_EMPTY", emptyOut.ErrorCode);

        // 入库完成变为有货
        Assert.True(conveyor.HandleCommand("c-in-1", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 })).Accepted);
        conveyor.Tick(TimeSpan.FromSeconds(2));
        Assert.True(conveyor.IsLoaded);

        // 有货时拒绝重复入库输送
        var occupiedIn = conveyor.HandleCommand("c-in-2", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));
        Assert.False(occupiedIn.Accepted);
        Assert.Equal("CONVEYOR_OCCUPIED", occupiedIn.ErrorCode);
    }

    [Fact]
    public void Shuttle_RejectsFetchAtEmptyConveyor_AndStoreAtOccupiedConveyor()
    {
        var (_, conveyor, shuttle) = CreateWorld();

        // 输送线空载时穿梭车取货被拒
        var fetchEmpty = shuttle.HandleCommand("s-fetch", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 }));
        Assert.False(fetchEmpty.Accepted);
        Assert.Equal("CONVEYOR_EMPTY", fetchEmpty.ErrorCode);

        // 让穿梭车在库位载货，同时让输送线入库变为有货
        Assert.True(shuttle.HandleCommand("s-fetch-loc", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 1, column = 2 })).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(2));
        Assert.True(conveyor.HandleCommand("c-in", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 })).Accepted);
        conveyor.Tick(TimeSpan.FromSeconds(2));

        // 输送线有货时穿梭车放货被拒
        var storeOccupied = shuttle.HandleCommand("s-store", DeviceCommands.Store,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 }));
        Assert.False(storeOccupied.Accepted);
        Assert.Equal("CONVEYOR_OCCUPIED", storeOccupied.ErrorCode);
    }

    [Fact]
    public void Conveyor_FaultDuringTransfer_DoesNotFlipIsLoaded()
    {
        // 入库故障：保持空载
        var (_, inboundFaulty, _) = CreateWorld(conveyorFault: FaultOnFirstTask());
        Assert.True(inboundFaulty.HandleCommand("c-in", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 })).Accepted);
        var inEvents = inboundFaulty.Tick(TimeSpan.FromSeconds(2));
        Assert.Contains(inEvents, e => e is TaskFailedEvent);
        Assert.False(inboundFaulty.IsLoaded);

        // 出库故障：保持有货（第 2 个任务故障）
        var secondTaskFault = new FaultInjector(
            new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 2 }, () => 1.0);
        var (_, outboundFaulty, _) = CreateWorld(conveyorFault: secondTaskFault);
        Assert.True(outboundFaulty.HandleCommand("c-in", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 })).Accepted);
        outboundFaulty.Tick(TimeSpan.FromSeconds(2));
        Assert.True(outboundFaulty.IsLoaded);

        Assert.True(outboundFaulty.HandleCommand("c-out", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 3, to = 1 })).Accepted);
        var outEvents = outboundFaulty.Tick(TimeSpan.FromSeconds(2));
        Assert.Contains(outEvents, e => e is TaskFailedEvent);
        Assert.True(outboundFaulty.IsLoaded);
    }

    [Fact]
    public void Shuttle_FaultAtConveyor_DoesNotFlipIsLoadedOnEitherDevice()
    {
        // Fetch 故障：车保持空载、输送线保持有货且不触发脏推送
        var (_, conveyor1, shuttle1) = CreateWorld(shuttleFault: FaultOnFirstTask());
        Assert.True(conveyor1.HandleCommand("c-in", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 })).Accepted);
        conveyor1.Tick(TimeSpan.FromSeconds(2));
        Assert.True(conveyor1.IsLoaded);

        Assert.True(shuttle1.HandleCommand("s-fetch", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        var fetchFailEvents = shuttle1.Tick(TimeSpan.FromSeconds(2));
        Assert.Contains(fetchFailEvents, e => e is TaskFailedEvent);
        Assert.False(shuttle1.IsLoaded);
        Assert.True(conveyor1.IsLoaded);
        Assert.Empty(conveyor1.Tick(TimeSpan.FromMilliseconds(50)));

        // Store 故障（第 2 个任务故障）：车保持有货、输送线保持空载且不触发脏推送
        var secondTaskFault = new FaultInjector(
            new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 2 }, () => 1.0);
        var (_, conveyor2, shuttle2) = CreateWorld(shuttleFault: secondTaskFault);
        Assert.True(shuttle2.HandleCommand("s-fetch-loc", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 1, column = 2 })).Accepted);
        shuttle2.Tick(TimeSpan.FromSeconds(2));
        Assert.True(shuttle2.IsLoaded);

        Assert.True(shuttle2.HandleCommand("s-store", DeviceCommands.Store,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        var storeFailEvents = shuttle2.Tick(TimeSpan.FromSeconds(3));
        Assert.Contains(storeFailEvents, e => e is TaskFailedEvent);
        Assert.True(shuttle2.IsLoaded);
        Assert.False(conveyor2.IsLoaded);
        Assert.Empty(conveyor2.Tick(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public void DeviceFactory_WiresConveyorIntoSimulationWorldForHandoff()
    {
        var bindings = DeviceFactory.Create(CreateLayout(), NoFaults());
        var conveyor = Assert.IsType<ConveyorSimulator>(bindings["CONVEYOR-01"].Device);
        var shuttle = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-01"].Device);

        // 空载取货应被 DeviceFactory 装配好的 world 拦截
        var rejected = shuttle.HandleCommand("s-1", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 }));
        Assert.False(rejected.Accepted);
        Assert.Equal("CONVEYOR_EMPTY", rejected.ErrorCode);

        // 入库后取货交接成功
        Assert.True(conveyor.HandleCommand("c-1", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 2 })).Accepted);
        conveyor.Tick(TimeSpan.FromSeconds(1));
        Assert.True(conveyor.IsLoaded);

        Assert.True(shuttle.HandleCommand("s-2", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(2));
        Assert.True(shuttle.IsLoaded);
        Assert.False(conveyor.IsLoaded);
    }

    [Fact]
    public void InboundTransfer_RejectedWhenLoadedShuttleIsOnConveyor_AndSucceedsAfterShuttleLeaves()
    {
        var (_, conveyor, shuttle) = CreateWorld();

        // 1. 穿梭车先在普通库位 (1,2,1) 取货，再载货移动到输送线格 (2,1,1) 停留
        Assert.True(shuttle.HandleCommand("s-fetch-loc", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 1, column = 2 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);

        Assert.True(shuttle.HandleCommand("s-move-to-conv", DeviceCommands.MoveTo,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.True(shuttle.IsLoaded);
        Assert.Equal(ConveyorPos, shuttle.CurrentPosition);
        Assert.False(conveyor.IsLoaded);

        // 2. 载货穿梭车停在输送线格上时，入库输送必须被物理防撞互锁拒绝
        var rejected = conveyor.HandleCommand("c-in-blocked", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));
        Assert.False(rejected.Accepted);
        Assert.Equal("CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE", rejected.ErrorCode);
        Assert.Equal(DeviceState.Idle, conveyor.State);
        Assert.False(conveyor.IsLoaded);

        // 3. 载货穿梭车离开输送线格至 (2,2,1) 后，入库输送恢复受理并成功
        Assert.True(shuttle.HandleCommand("s-leave-conv", DeviceCommands.MoveTo,
            JsonSerializer.SerializeToElement(new { row = 2, column = 2 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.Equal(new Position(2, 2, 1), shuttle.CurrentPosition);

        var accepted = conveyor.HandleCommand("c-in-ok", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));
        Assert.True(accepted.Accepted);
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.True(conveyor.IsLoaded);
    }

    [Fact]
    public void InboundTransfer_AllowedWhenEmptyShuttleIsOnConveyor()
    {
        var (_, conveyor, shuttle) = CreateWorld();

        // 空载穿梭车移动到输送线格 (2,1,1) 停留
        Assert.True(shuttle.HandleCommand("s-empty-to-conv", DeviceCommands.MoveTo,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.False(shuttle.IsLoaded);
        Assert.Equal(ConveyorPos, shuttle.CurrentPosition);

        // 空载穿梭车不触发撞货拦截，入库输送应正常受理
        var result = conveyor.HandleCommand("c-in-with-empty", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));
        Assert.True(result.Accepted);
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.True(conveyor.IsLoaded);
    }

    [Fact]
    public void InboundTransfer_RejectedRightAfterShuttleFetchBeforeShuttleMovesOffConveyor()
    {
        var (_, conveyor, shuttle) = CreateWorld();

        // 第一笔入库输送并由穿梭车在输送线格完成 Fetch
        Assert.True(conveyor.HandleCommand("c-in-1", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 })).Accepted);
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);

        Assert.True(shuttle.HandleCommand("s-fetch-1", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.True(shuttle.IsLoaded);
        Assert.Equal(ConveyorPos, shuttle.CurrentPosition);
        Assert.False(conveyor.IsLoaded);

        // 此时输送线虽已空载，但刚取货的载货穿梭车尚未离开输送线格，第二笔入库必须被拒绝
        var secondInbound = conveyor.HandleCommand("c-in-2-blocked", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));
        Assert.False(secondInbound.Accepted);
        Assert.Equal("CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE", secondInbound.ErrorCode);
    }

    [Fact]
    public void OutboundTransfer_NotBlockedByShuttleOnConveyor()
    {
        var (_, conveyor, shuttle) = CreateWorld();

        // 穿梭车取货后在输送线格放货，随后停留在该格（已空载），输送线出库输送应正常执行
        Assert.True(shuttle.HandleCommand("s-fetch", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 1, column = 2 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);

        Assert.True(shuttle.HandleCommand("s-store", DeviceCommands.Store,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.False(shuttle.IsLoaded);
        Assert.True(conveyor.IsLoaded);

        var outbound = conveyor.HandleCommand("c-out", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 3, to = 1 }));
        Assert.True(outbound.Accepted);
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.False(conveyor.IsLoaded);
    }
}
