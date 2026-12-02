using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ShuttleHoistTests
{
    private static (SimulationWorld World, ShuttleSimulator Shuttle, LiftSimulator Lift) Create(
        FaultInjector? liftFaults = null)
    {
        var gridSpec = new GridSpec
        {
            DefaultType = GridCellType.Location,
            DefaultConnectivity = [GridDirection.East, GridDirection.West],
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.South, GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.ChargingStation, [GridDirection.South, GridDirection.West]),
                new GridCellSpec(1, 2, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
                new GridCellSpec(1, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
                new GridCellSpec(2, 1, 1, GridCellType.HoistAccess, [GridDirection.South, GridDirection.East]),
                new GridCellSpec(2, 1, 2, GridCellType.ChargingStation, [GridDirection.South, GridDirection.West]),
                new GridCellSpec(2, 2, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
                new GridCellSpec(2, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 2),
            [
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = gridSpec,
        };
        var grid = GridMapBuilder.Build(layout);
        var world = new SimulationWorld(grid);
        var lift = new LiftSimulator(
            new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
            new SimulationParameters(), liftFaults ?? NoFaults(), world);
        var shuttle = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1),
            grid, new SimulationParameters(), NoFaults(), world);
        world.Register(lift);
        world.Register(shuttle);
        return (world, shuttle, lift);
    }

    private static FaultInjector NoFaults() =>
        new(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);

    private static JsonElement EnterArgs(string hoistId) =>
        JsonSerializer.SerializeToElement(new { hoistId });

    private static JsonElement MoveArgs(int row, int column) =>
        JsonSerializer.SerializeToElement(new { row, column });

    [Fact]
    public void EnterHoist_BindsShuttleToLift()
    {
        var (world, shuttle, lift) = Create();

        var result = shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01"));
        Assert.True(result.Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.True(shuttle.InHoist);
        Assert.Equal("LIFT-01", shuttle.HoistId);
        Assert.Same(shuttle, world.FindLoadedShuttle("LIFT-01"));
    }

    [Fact]
    public void LiftMoveTo_UpdatesLoadedShuttleLayer()
    {
        var (world, shuttle, lift) = Create();
        shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01"));
        shuttle.Tick(TimeSpan.FromSeconds(1));

        lift.HandleCommand("step-2", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 }));
        var events = lift.Tick(TimeSpan.FromSeconds(4));

        Assert.Equal(2, shuttle.CurrentPosition.Layer);
        Assert.Contains(events, e => e is DeviceStatusChangedEvent status
                                     && status.Status.DeviceId == "SHUTTLE-01");
    }

    [Fact]
    public void ExitHoist_UnbindsAndMovesShuttle()
    {
        var (world, shuttle, lift) = Create();
        shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01"));
        shuttle.Tick(TimeSpan.FromSeconds(1));

        var result = shuttle.HandleCommand("step-2", "ExitHoist", MoveArgs(2, 1));
        Assert.True(result.Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.False(shuttle.InHoist);
        Assert.Null(shuttle.HoistId);
        Assert.Null(world.FindLoadedShuttle("LIFT-01"));
        Assert.Equal(new Position(2, 1, 1), shuttle.CurrentPosition);
    }

    [Fact]
    public void SecondShuttle_CannotEnterOccupiedLift()
    {
        var (world, shuttle, lift) = Create();
        var second = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-02", DeviceType.Shuttle, 5102, Row: 2, Column: 1),
            world.Grid, new SimulationParameters(), NoFaults(), world);
        world.Register(second);

        shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01"));
        shuttle.Tick(TimeSpan.FromSeconds(1));

        var result = second.HandleCommand("step-2", "EnterHoist", EnterArgs("LIFT-01"));
        Assert.False(result.Accepted);
        Assert.Equal("HOIST_BUSY", result.ErrorCode);
    }

    [Fact]
    public void FailedLiftMove_KeepsLiftAndShuttleOnOriginalLayer()
    {
        var (world, shuttle, lift) = Create(
            new FaultInjector(new FaultInjectionOptions { FailOnTaskNumber = 1 }, () => 1.0));
        shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01"));
        shuttle.Tick(TimeSpan.FromSeconds(1));

        lift.HandleCommand("step-2", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 }));
        var events = lift.Tick(TimeSpan.FromSeconds(4));

        Assert.Contains(events, e => e is TaskFailedEvent);
        Assert.Equal(1, lift.CurrentPosition.Layer);
        Assert.Equal(1, lift.Snapshot().Position!.Layer);
        Assert.Equal(1, shuttle.CurrentPosition.Layer);
        Assert.True(shuttle.InHoist);
        Assert.Same(shuttle, world.FindLoadedShuttle("LIFT-01"));
        Assert.Equal(DeviceState.Fault, lift.State);
    }

    [Fact]
    public void LiftMoveTo_WhileShuttleEntering_IsRejected()
    {
        var (_, shuttle, lift) = Create();
        Assert.True(shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01")).Accepted);

        var result = lift.HandleCommand("step-2", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 }));

        Assert.False(result.Accepted);
        Assert.Equal("HOIST_RESERVED", result.ErrorCode);
    }

    [Fact]
    public void ExitHoist_WhileLiftBusy_IsRejected()
    {
        var (_, shuttle, lift) = Create();
        shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01"));
        shuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.True(lift.HandleCommand("step-2", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 })).Accepted);

        var result = shuttle.HandleCommand("step-3", "ExitHoist", MoveArgs(2, 1));

        Assert.False(result.Accepted);
        Assert.Equal("HOIST_BUSY", result.ErrorCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void LiftMoveTo_OutOfRangeLayer_IsRejected(int layer)
    {
        var (_, _, lift) = Create();

        var result = lift.HandleCommand("step-1", "MoveTo", JsonSerializer.SerializeToElement(new { layer }));

        Assert.False(result.Accepted);
        Assert.Equal("INVALID_LAYER", result.ErrorCode);
    }

    [Fact]
    public void MoveTo_IntoOrThroughHoistAccess_IsRejectedWithHoistAccessForbidden()
    {
        var (_, shuttle, _) = Create();

        // 直接以 HoistAccess 格 (1,1,1) 为目标应被拒绝
        var intoHoist = shuttle.HandleCommand("step-into", "MoveTo", MoveArgs(1, 1));
        Assert.False(intoHoist.Accepted);
        Assert.Equal("HOIST_ACCESS_FORBIDDEN", intoHoist.ErrorCode);

        // 当从 (2,1,1) 到 (1,2,1) 仅存在经 (1,1,1) 井道格的路径时，借道移动同样被拒绝
        var chokeGridSpec = new GridSpec
        {
            DefaultType = GridCellType.Location,
            DefaultConnectivity = [],
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.South, GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.ChargingStation, [GridDirection.West]),
                new GridCellSpec(1, 2, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
                new GridCellSpec(1, 2, 2, GridCellType.Location, [GridDirection.West]),
            ],
        };
        var chokeLayout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 1),
            [
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = chokeGridSpec,
        };
        var chokeGrid = GridMapBuilder.Build(chokeLayout);
        var chokeWorld = new SimulationWorld(chokeGrid);
        var chokeShuttle = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1),
            chokeGrid, new SimulationParameters(), NoFaults(), chokeWorld);

        var throughHoist = chokeShuttle.HandleCommand("step-through", "MoveTo", MoveArgs(1, 2));
        Assert.False(throughHoist.Accepted);
        Assert.Equal("HOIST_ACCESS_FORBIDDEN", throughHoist.ErrorCode);
    }

    [Fact]
    public void EnterHoist_FromAdjacentOutsideCell_SucceedsWhenLiftAtSameLayer_AndRejectsWhenLiftOnOtherLayer()
    {
        var (_, shuttle, lift) = Create();

        // 先将提升机移到 2 层
        Assert.True(lift.HandleCommand("lift-to-2", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 })).Accepted);
        lift.Tick(TimeSpan.FromSeconds(4));
        Assert.Equal(2, lift.CurrentPosition.Layer);

        // 提升机不在同层时拒绝进梯
        var wrongLayer = shuttle.HandleCommand("enter-wrong-layer", "EnterHoist", EnterArgs("LIFT-01"));
        Assert.False(wrongLayer.Accepted);
        Assert.Equal("LIFT_NOT_AT_LAYER", wrongLayer.ErrorCode);

        // 提升机回到 1 层后，外侧邻格 (2,1,1) 进梯成功并进入 (1,1,1)
        Assert.True(lift.HandleCommand("lift-to-1", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 1 })).Accepted);
        lift.Tick(TimeSpan.FromSeconds(4));

        var enter = shuttle.HandleCommand("enter-ok", "EnterHoist", EnterArgs("LIFT-01"));
        Assert.True(enter.Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.True(shuttle.InHoist);
        Assert.Equal("LIFT-01", shuttle.HoistId);
        Assert.Equal(new Position(1, 1, 1), shuttle.CurrentPosition);
    }

    [Fact]
    public void EnterHoist_RejectsWhenLiftHasCargo()
    {
        var (_, shuttle, lift) = Create();

        lift.SetCargo(true);
        Assert.True(lift.HasCargo);
        Assert.True(lift.Snapshot().IsLoaded);

        var result = shuttle.HandleCommand("enter-cargo", "EnterHoist", EnterArgs("LIFT-01"));
        Assert.False(result.Accepted);
        Assert.Equal("HOIST_HAS_CARGO", result.ErrorCode);
    }

    [Fact]
    public void ExitHoist_ToHoistAccessCellItself_IsRejected_AndExitToAdjacentOutsideCellSucceeds()
    {
        var (world, shuttle, lift) = Create();

        Assert.True(shuttle.HandleCommand("step-enter", "EnterHoist", EnterArgs("LIFT-01")).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.True(lift.HandleCommand("step-lift", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 })).Accepted);
        lift.Tick(TimeSpan.FromSeconds(4));

        // 停在井道格本身 (1,1) 必须被拒绝
        var exitToSelf = shuttle.HandleCommand("step-exit-bad", "ExitHoist", MoveArgs(1, 1));
        Assert.False(exitToSelf.Accepted);
        Assert.Equal("INVALID_EXIT_TARGET", exitToSelf.ErrorCode);

        // 驶出至相邻非井道外侧格 (2,1) 成功
        var exitOutside = shuttle.HandleCommand("step-exit-ok", "ExitHoist", MoveArgs(2, 1));
        Assert.True(exitOutside.Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.False(shuttle.InHoist);
        Assert.Null(shuttle.HoistId);
        Assert.Null(world.FindLoadedShuttle("LIFT-01"));
        Assert.Equal(new Position(2, 1, 2), shuttle.CurrentPosition);
    }

    [Fact]
    public void LiftMoveTo_WhileLoadedShuttleIsExiting_IsRejectedWithShuttleBusyInHoist()
    {
        var (_, shuttle, lift) = Create();

        Assert.True(shuttle.HandleCommand("step-enter", "EnterHoist", EnterArgs("LIFT-01")).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(1));

        // 穿梭车开始出梯（Busy 尚未完成 Tick）
        Assert.True(shuttle.HandleCommand("step-exit", "ExitHoist", MoveArgs(2, 1)).Accepted);
        Assert.Equal(DeviceState.Busy, shuttle.State);

        var liftMove = lift.HandleCommand("step-lift", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 }));
        Assert.False(liftMove.Accepted);
        Assert.Equal("SHUTTLE_BUSY_IN_HOIST", liftMove.ErrorCode);
    }
}
