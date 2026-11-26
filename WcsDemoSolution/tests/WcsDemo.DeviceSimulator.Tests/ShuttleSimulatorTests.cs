using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ShuttleSimulatorTests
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

    private static ShuttleSimulator CreateShuttle(
        int row = 2,
        int column = 1,
        double battery = 80)
    {
        return new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101,
                Row: row, Column: column, Layer: 1, InitialBattery: battery),
            Grid(),
            new SimulationParameters(),
            new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0));
    }

    private static JsonElement Args(int row, int column) =>
        JsonSerializer.SerializeToElement(new { row, column });

    [Fact]
    public void MoveTo_TravelTimeIsCellsTimesPerCell()
    {
        var shuttle = CreateShuttle(column: 1);
        var result = shuttle.HandleCommand("step-1", "MoveTo", Args(2, 3));

        Assert.True(result.Accepted);
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(1.9)));
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
        Assert.Equal(new Position(2, 3, 1), shuttle.CurrentPosition);
    }

    [Fact]
    public void MoveTo_CrossLayer_IsRejected()
    {
        var shuttle = CreateShuttle();

        var result = shuttle.HandleCommand("step-1", "MoveTo",
            JsonSerializer.SerializeToElement(new { row = 2, column = 3, layer = 2 }));

        Assert.False(result.Accepted);
        Assert.Equal("LAYER_MISMATCH", result.ErrorCode);
    }

    [Fact]
    public void MoveTo_Unreachable_IsRejected()
    {
        var shuttle = CreateShuttle();
        var result = shuttle.HandleCommand("step-1", "MoveTo", Args(1, 1));

        Assert.False(result.Accepted);
        Assert.Equal("UNREACHABLE", result.ErrorCode);
    }

    [Fact]
    public void Fetch_SetsLoadedAndAddsForkTime()
    {
        var shuttle = CreateShuttle(column: 1);
        shuttle.HandleCommand("step-1", "Fetch", Args(2, 2));

        // 1 格 × 1.0s + 叉取 2.0s = 3s
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(2.9)));
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
        Assert.True(shuttle.IsLoaded);
        Assert.True(shuttle.Snapshot().IsLoaded);
    }

    [Fact]
    public void Store_ClearsLoaded()
    {
        var shuttle = CreateShuttle(column: 1);
        shuttle.HandleCommand("step-1", "Fetch", Args(2, 2));
        shuttle.Tick(TimeSpan.FromSeconds(3));

        shuttle.HandleCommand("step-2", "Store", Args(2, 1));
        shuttle.Tick(TimeSpan.FromSeconds(3));

        Assert.False(shuttle.IsLoaded);
    }

    [Fact]
    public void FaultInjectedFetch_DoesNotSetLoaded()
    {
        var shuttle = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101,
                Row: 2, Column: 1, Layer: 1, InitialBattery: 80),
            Grid(),
            new SimulationParameters(),
            new FaultInjector(new FaultInjectionOptions { FailOnTaskNumber = 1 }, () => 1.0));

        var result = shuttle.HandleCommand("step-1", "Fetch", Args(2, 2));
        Assert.True(result.Accepted);

        // 1 格 × 1.0s + 叉取 2.0s = 3s，第 1 次任务按计划注入故障
        var events = shuttle.Tick(TimeSpan.FromSeconds(3));

        Assert.Contains(events, e => e is TaskFailedEvent);
        Assert.False(shuttle.IsLoaded);
        Assert.False(shuttle.Snapshot().IsLoaded);
    }

    [Fact]
    public void CompletingTask_DrainsBattery()
    {
        var shuttle = CreateShuttle(battery: 80);
        shuttle.HandleCommand("step-1", "Fetch", Args(2, 3));

        // 2 格 × 1.0s + 叉取 2.0s = 4s
        shuttle.Tick(TimeSpan.FromSeconds(4));

        // (2 格 × 0.2) + 叉取 0.5 = 0.9
        Assert.Equal(79.1, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void IdleAtChargingStation_StartsCharging()
    {
        var shuttle = CreateShuttle(column: 4, battery: 50);

        var events = shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
        Assert.Equal(DeviceState.Charging, shuttle.State);
        Assert.Equal(50.5, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void IdleAtChargingStation_NonFirstRow_StartsChargingInCompatibleLayout()
    {
        // 兼容模式下充电桩按列覆盖所有排，第 3 排同样可充电并升温电量。
        var shuttle = CreateShuttle(row: 3, column: 4, battery: 50);

        var events = shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
        Assert.Equal(DeviceState.Charging, shuttle.State);
        Assert.Equal(50.5, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void Charging_ReachesTarget_StopsAndRemainsAtStation()
    {
        var shuttle = CreateShuttle(column: 4, battery: 89.5);

        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(ChargingState.FullyCharged, shuttle.ChargingState);
        Assert.Equal(new Position(2, 4, 1), shuttle.CurrentPosition);
    }

    [Fact]
    public void HandleCommand_WithMissingArgs_IsRejectedWithInvalidArgs()
    {
        var shuttle = CreateShuttle();

        var result = shuttle.HandleCommand("step-1", "MoveTo",
            JsonSerializer.SerializeToElement(new { row = 2 }));

        Assert.False(result.Accepted);
        Assert.Equal("INVALID_ARGS", result.ErrorCode);
    }

    [Fact]
    public void Fetch_WhenAlreadyLoaded_IsRejected()
    {
        var shuttle = CreateShuttle(column: 1);
        shuttle.HandleCommand("step-1", "Fetch", Args(2, 2));
        shuttle.Tick(TimeSpan.FromSeconds(3));

        var result = shuttle.HandleCommand("step-2", "Fetch", Args(2, 3));

        Assert.False(result.Accepted);
        Assert.Equal("ALREADY_LOADED", result.ErrorCode);
    }

    [Fact]
    public void Store_WhenNotLoaded_IsRejected()
    {
        var shuttle = CreateShuttle(column: 1);

        var result = shuttle.HandleCommand("step-1", "Store", Args(2, 2));

        Assert.False(result.Accepted);
        Assert.Equal("NOT_LOADED", result.ErrorCode);
    }
}
