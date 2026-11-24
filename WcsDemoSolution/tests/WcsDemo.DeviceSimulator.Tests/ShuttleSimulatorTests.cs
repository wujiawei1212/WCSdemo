using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ShuttleSimulatorTests
{
    private static readonly ChargingStationSpec[] Stations = [new(1, 10), new(2, 10)];

    private static ShuttleSimulator CreateShuttle(
        int column = 1,
        int layer = 1,
        double battery = 80)
    {
        return new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: column, Layer: layer, InitialBattery: battery),
            Stations,
            new SimulationParameters(),
            new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0));
    }

    private static JsonElement Args(int column, int layer) =>
        JsonSerializer.SerializeToElement(new { column, layer });

    [Fact]
    public void MoveTo_TravelTimeIsCellsTimesPerCell()
    {
        var shuttle = CreateShuttle(column: 1, layer: 1);
        shuttle.HandleCommand("step-1", "MoveTo", Args(4, 2));

        // 列差 3 + 层差 1 = 4 格 × 1.0s = 4s
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(3.9)));
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
        Assert.Equal(new Position(1, 4, 2), shuttle.CurrentPosition);
    }

    [Fact]
    public void Fetch_AddsForkTime()
    {
        var shuttle = CreateShuttle(column: 1, layer: 1);
        shuttle.HandleCommand("step-1", "Fetch", Args(2, 1));

        // 1 格 × 1.0s + 叉取 2.0s = 3s
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(2.9)));
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
    }

    [Fact]
    public void CompletingTask_DrainsBattery()
    {
        var shuttle = CreateShuttle(battery: 80);
        shuttle.HandleCommand("step-1", "Fetch", Args(3, 1));

        // 2 格移动 2s + 叉取 2s = 4s
        shuttle.Tick(TimeSpan.FromSeconds(4));

        // (2 格 × 0.2) + 叉取 0.5 = 0.9
        Assert.Equal(79.1, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void CustomParameters_AreUsed()
    {
        var shuttle = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Column: 1, Layer: 1),
            Stations,
            new SimulationParameters { TravelSecondsPerCell = 0.5, ForkSecondsPerOperation = 0.5 },
            new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0));

        shuttle.HandleCommand("step-1", "MoveTo", Args(3, 1));

        // 2 格 × 0.5s = 1s
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(1)), e => e is TaskCompletedEvent);
    }

    [Fact]
    public void IdleAtChargingStation_StartsCharging()
    {
        var shuttle = CreateShuttle(column: 10, layer: 1, battery: 50);

        var events = shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
        Assert.Equal(DeviceState.Charging, shuttle.State);
        Assert.Equal(ChargingState.Charging, shuttle.ChargingState);
        Assert.Equal(50.5, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void Charging_ReachesTarget_StopsAndBecomesIdle()
    {
        var shuttle = CreateShuttle(column: 10, layer: 1, battery: 89.5);

        var events = shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(ChargingState.FullyCharged, shuttle.ChargingState);
        Assert.Equal(90.0, shuttle.BatteryLevel, 3);
        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
    }

    [Fact]
    public void Charging_EmitsPeriodicStatusReport()
    {
        var shuttle = CreateShuttle(column: 10, layer: 1, battery: 50);

        shuttle.Tick(TimeSpan.FromSeconds(1));
        var events = shuttle.Tick(TimeSpan.FromSeconds(5));

        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
    }

    [Fact]
    public void IdleNotAtStation_DoesNotCharge()
    {
        var shuttle = CreateShuttle(column: 1, layer: 1, battery: 50);

        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(50.0, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void HandleCommand_WithMissingArgs_IsRejectedWithInvalidArgs()
    {
        var shuttle = CreateShuttle();

        var result = shuttle.HandleCommand("step-1", "MoveTo", JsonSerializer.SerializeToElement(new { column = 2 }));

        Assert.False(result.Accepted);
        Assert.Equal("INVALID_ARGS", result.ErrorCode);
    }
}
