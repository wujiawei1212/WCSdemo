using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class SimulationWorldTests
{
    private static GridMap Grid()
    {
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(3, 4, 1),
            [new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1)],
            [new ChargingStationSpec(1, 4, 2)]);
        return GridMapBuilder.Build(layout);
    }

    private static FaultInjector NoFaults() =>
        new(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);

    private static ShuttleSimulator CreateShuttle(
        GridMap grid,
        SimulationWorld world,
        string deviceId,
        int port,
        FaultInjector? faultInjector = null) =>
        new(new DeviceSpec(deviceId, DeviceType.Shuttle, port, Row: 2, Column: 2, Layer: 1),
            grid,
            new SimulationParameters(),
            faultInjector ?? NoFaults(),
            world);

    private static LiftSimulator CreateLift(GridMap grid) =>
        new(new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 2, Column: 1, Layer: 1),
            new SimulationParameters(),
            NoFaults());

    private static JsonElement EnterArgs() =>
        JsonSerializer.SerializeToElement(new { hoistId = "LIFT-01" });

    [Fact]
    public void TryReserve_IsExclusiveUntilReleased()
    {
        var grid = Grid();
        var world = new SimulationWorld(grid);
        var first = CreateShuttle(grid, world, "SHUTTLE-01", 5101);
        var second = CreateShuttle(grid, world, "SHUTTLE-02", 5102);

        Assert.True(world.TryReserve("LIFT-01", first));
        Assert.False(world.TryReserve("LIFT-01", second));

        world.Release(first);
        Assert.True(world.TryReserve("LIFT-01", second));
    }

    [Fact]
    public void Bind_TransfersReservationToLoaded()
    {
        var grid = Grid();
        var world = new SimulationWorld(grid);
        var first = CreateShuttle(grid, world, "SHUTTLE-01", 5101);
        var second = CreateShuttle(grid, world, "SHUTTLE-02", 5102);

        Assert.True(world.TryReserve("LIFT-01", first));
        world.Bind("LIFT-01", first);

        Assert.Same(first, world.FindLoadedShuttle("LIFT-01"));
        Assert.False(world.TryReserve("LIFT-01", second));

        // 已载状态独立于预留表：释放预留不会移除已载车
        world.Release(first);
        Assert.Same(first, world.FindLoadedShuttle("LIFT-01"));
        Assert.False(world.TryReserve("LIFT-01", second));
    }

    [Fact]
    public void Unbind_ClearsLoadedAndAllowsReservation()
    {
        var grid = Grid();
        var world = new SimulationWorld(grid);
        var first = CreateShuttle(grid, world, "SHUTTLE-01", 5101);
        var second = CreateShuttle(grid, world, "SHUTTLE-02", 5102);

        Assert.True(world.TryReserve("LIFT-01", first));
        world.Bind("LIFT-01", first);
        world.Unbind(first);

        Assert.Null(world.FindLoadedShuttle("LIFT-01"));
        Assert.True(world.TryReserve("LIFT-01", second));
    }

    [Fact]
    public void SecondShuttle_EnterHoistBeforeFirstCompletes_IsRejected()
    {
        var grid = Grid();
        var world = new SimulationWorld(grid);
        var lift = CreateLift(grid);
        var first = CreateShuttle(grid, world, "SHUTTLE-01", 5101);
        var second = CreateShuttle(grid, world, "SHUTTLE-02", 5102);
        world.Register(lift);
        world.Register(first);
        world.Register(second);

        // 第一台尚未 Tick 完成（进入动画中），预留已生效
        Assert.True(first.HandleCommand("step-1", "EnterHoist", EnterArgs()).Accepted);

        var result = second.HandleCommand("step-2", "EnterHoist", EnterArgs());

        Assert.False(result.Accepted);
        Assert.Equal("HOIST_BUSY", result.ErrorCode);
    }

    [Fact]
    public void FailedEnterHoist_ReleasesReservation()
    {
        var grid = Grid();
        var world = new SimulationWorld(grid);
        var lift = CreateLift(grid);
        var faulty = CreateShuttle(grid, world, "SHUTTLE-01", 5101,
            new FaultInjector(new FaultInjectionOptions { FailOnTaskNumber = 1 }, () => 1.0));
        var other = CreateShuttle(grid, world, "SHUTTLE-02", 5102);
        world.Register(lift);
        world.Register(faulty);
        world.Register(other);

        Assert.True(faulty.HandleCommand("step-1", "EnterHoist", EnterArgs()).Accepted);
        var events = faulty.Tick(TimeSpan.FromSeconds(1));

        Assert.Contains(events, e => e is TaskFailedEvent);
        Assert.False(faulty.InHoist);
        Assert.Null(faulty.HoistId);
        Assert.Null(world.FindLoadedShuttle("LIFT-01"));

        var result = other.HandleCommand("step-2", "EnterHoist", EnterArgs());
        Assert.True(result.Accepted);
    }

    [Fact]
    public void FindLiftAt_ReturnsLiftMatchingRowAndColumn()
    {
        var grid = Grid();
        var world = new SimulationWorld(grid);
        var lift = CreateLift(grid);
        world.Register(lift);

        Assert.Same(lift, world.FindLiftAt(2, 1));
        Assert.Null(world.FindLiftAt(1, 1));
    }

    [Fact]
    public void UnbindByHoist_ClearsLoadedAndReservedState()
    {
        var grid = Grid();
        var world = new SimulationWorld(grid);
        var first = CreateShuttle(grid, world, "SHUTTLE-01", 5101);
        var second = CreateShuttle(grid, world, "SHUTTLE-02", 5102);

        Assert.True(world.TryReserve("LIFT-01", first));
        world.Bind("LIFT-01", first);
        Assert.Same(first, world.FindLoadedShuttle("LIFT-01"));

        world.UnbindByHoist("LIFT-01");

        Assert.Null(world.FindLoadedShuttle("LIFT-01"));
        Assert.False(world.IsReserved("LIFT-01"));
        Assert.True(world.TryReserve("LIFT-01", second));
    }
}
