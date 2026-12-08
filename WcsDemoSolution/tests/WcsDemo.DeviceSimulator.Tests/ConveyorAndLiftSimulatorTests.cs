using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ConveyorAndLiftSimulatorTests
{
    private static FaultInjector NoFaults() =>
        new(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);

    [Fact]
    public void Conveyor_TransferDurationIsSegmentsTimesPerSegment()
    {
        var conveyor = new ConveyorSimulator(
            new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201),
            new SimulationParameters(), NoFaults());

        conveyor.HandleCommand("step-1", "Transfer",
            JsonSerializer.SerializeToElement(new { from = 1, to = 5 }));

        // 4 段 × 1.5s = 6s（5.9s 超过默认 5s 周期上报间隔，应上报一次状态但任务尚未完成）
        var midEvents = conveyor.Tick(TimeSpan.FromSeconds(5.9));
        Assert.DoesNotContain(midEvents, e => e is TaskCompletedEvent or TaskFailedEvent);
        Assert.Contains(midEvents, e => e is DeviceStatusChangedEvent { Status.State: DeviceState.Busy });
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
    }

    [Fact]
    public void Conveyor_UsesCustomSegmentTime()
    {
        var conveyor = new ConveyorSimulator(
            new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201),
            new SimulationParameters { ConveyorSecondsPerSegment = 0.5 }, NoFaults());

        conveyor.HandleCommand("step-1", "Transfer",
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));

        // 2 段 × 0.5s = 1s
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(1)), e => e is TaskCompletedEvent);
    }

    [Fact]
    public void Conveyor_UnknownCommand_IsRejected()
    {
        var conveyor = new ConveyorSimulator(
            new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201),
            new SimulationParameters(), NoFaults());

        var result = conveyor.HandleCommand("step-1", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 }));

        Assert.False(result.Accepted);
        Assert.Equal("UNKNOWN_COMMAND", result.ErrorCode);
    }

    [Fact]
    public void Lift_MoveToDurationIsFloorsTimesPerFloor()
    {
        var lift = new LiftSimulator(
            new DeviceSpec("LIFT-01", DeviceType.Lift, 5301),
            new SimulationParameters(), NoFaults());

        lift.HandleCommand("step-1", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 3 }));

        // 2 层 × 4s = 8s（7.9s 超过默认 5s 周期上报间隔，应上报一次状态但任务尚未完成）
        var midEvents = lift.Tick(TimeSpan.FromSeconds(7.9));
        Assert.DoesNotContain(midEvents, e => e is TaskCompletedEvent or TaskFailedEvent);
        Assert.Contains(midEvents, e => e is DeviceStatusChangedEvent { Status.State: DeviceState.Busy });
        Assert.Contains(lift.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
        Assert.Equal(3, lift.CurrentPosition.Layer);
    }

    [Fact]
    public void Lift_ReportsPositionLayer()
    {
        var lift = new LiftSimulator(
            new DeviceSpec("LIFT-01", DeviceType.Lift, 5301),
            new SimulationParameters(), NoFaults());

        Assert.Equal(1, lift.Snapshot().Position!.Layer);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 0)]
    public void Conveyor_NonPositiveSegment_IsRejected(int from, int to)
    {
        var conveyor = new ConveyorSimulator(
            new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201),
            new SimulationParameters(), NoFaults());

        var result = conveyor.HandleCommand("step-1", "Transfer",
            JsonSerializer.SerializeToElement(new { from, to }));

        Assert.False(result.Accepted);
        Assert.Equal("INVALID_SEGMENT", result.ErrorCode);
    }

    [Fact]
    public void Lift_NonPositiveLayer_IsRejected()
    {
        var lift = new LiftSimulator(
            new DeviceSpec("LIFT-01", DeviceType.Lift, 5301),
            new SimulationParameters(), NoFaults());

        var result = lift.HandleCommand("step-1", "MoveTo",
            JsonSerializer.SerializeToElement(new { layer = 0 }));

        Assert.False(result.Accepted);
        Assert.Equal("INVALID_LAYER", result.ErrorCode);
    }

    [Fact]
    public void IdleConveyor_EmitsPeriodicStatusReport_EveryStatusReportIntervalSeconds()
    {
        var conveyor = new ConveyorSimulator(
            new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201),
            new SimulationParameters { StatusReportIntervalSeconds = 5 }, NoFaults());

        Assert.Empty(conveyor.Tick(TimeSpan.FromSeconds(4.9)));
        var first = conveyor.Tick(TimeSpan.FromSeconds(0.1));
        Assert.Single(first.OfType<DeviceStatusChangedEvent>());
        Assert.Empty(conveyor.Tick(TimeSpan.FromSeconds(4.9)));
        var second = conveyor.Tick(TimeSpan.FromSeconds(0.1));
        Assert.Single(second.OfType<DeviceStatusChangedEvent>());
    }

    [Fact]
    public void IdleLift_EmitsPeriodicStatusReport_EveryStatusReportIntervalSeconds()
    {
        var lift = new LiftSimulator(
            new DeviceSpec("LIFT-01", DeviceType.Lift, 5301),
            new SimulationParameters { StatusReportIntervalSeconds = 5 }, NoFaults());

        Assert.Empty(lift.Tick(TimeSpan.FromSeconds(4.9)));
        var first = lift.Tick(TimeSpan.FromSeconds(0.1));
        Assert.Single(first.OfType<DeviceStatusChangedEvent>());
        Assert.Empty(lift.Tick(TimeSpan.FromSeconds(4.9)));
        var second = lift.Tick(TimeSpan.FromSeconds(0.1));
        Assert.Single(second.OfType<DeviceStatusChangedEvent>());
    }
}
