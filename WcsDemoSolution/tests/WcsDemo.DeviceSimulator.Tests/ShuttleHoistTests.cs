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
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1),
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
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1),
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
            new DeviceSpec("SHUTTLE-02", DeviceType.Shuttle, 5102, Row: 1, Column: 1),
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
}
