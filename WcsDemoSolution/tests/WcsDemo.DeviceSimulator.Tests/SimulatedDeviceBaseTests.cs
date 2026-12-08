using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class SimulatedDeviceBaseTests
{
    private static JsonElement NoArgs =>
        JsonSerializer.SerializeToElement(new { });

    private static FakeDevice CreateDevice(FaultInjectionOptions? faultOptions = null) =>
        new(new FaultInjector(faultOptions ?? new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0));

    [Fact]
    public void DefaultSimulationParameters_MatchDesignDefaults()
    {
        var parameters = new SimulationParameters();

        Assert.Equal(1.0, parameters.TravelSecondsPerCell);
        Assert.Equal(2.0, parameters.ForkSecondsPerOperation);
        Assert.Equal(1.5, parameters.ConveyorSecondsPerSegment);
        Assert.Equal(4.0, parameters.LiftSecondsPerLayer);
        Assert.Equal(0.2, parameters.BatteryDrainPerCell);
        Assert.Equal(0.5, parameters.ForkBatteryDrain);
        Assert.Equal(1.0, parameters.StandbyBatteryDrainPerMinute);
        Assert.Equal(0.5, parameters.ChargeRatePerSecond);
        Assert.Equal(90.0, parameters.TargetChargeLevel);
        Assert.Equal(5, parameters.StatusReportIntervalSeconds);
    }

    [Fact]
    public void NewDevice_IsIdle()
    {
        var device = CreateDevice();

        Assert.Equal(DeviceState.Idle, device.State);
        Assert.False(device.IsBusy);
    }

    [Fact]
    public void HandleCommand_WhenIdle_AcceptsAndBecomesBusy()
    {
        var device = CreateDevice();

        var result = device.HandleCommand("step-1", "Wait", NoArgs);

        Assert.True(result.Accepted);
        Assert.Equal(DeviceState.Busy, device.State);
        Assert.True(device.IsBusy);
    }

    [Fact]
    public void HandleCommand_WhenBusy_IsRejected()
    {
        var device = CreateDevice();
        device.HandleCommand("step-1", "Wait", NoArgs);

        var result = device.HandleCommand("step-2", "Wait", NoArgs);

        Assert.False(result.Accepted);
        Assert.Equal("DEVICE_BUSY", result.ErrorCode);
    }

    [Fact]
    public void HandleCommand_UnknownCommand_IsRejected()
    {
        var device = CreateDevice();

        var result = device.HandleCommand("step-1", "Fly", NoArgs);

        Assert.False(result.Accepted);
        Assert.Equal("UNKNOWN_COMMAND", result.ErrorCode);
    }

    [Fact]
    public void Tick_WhenDurationElapsed_EmitsCompletedAndReturnsIdle()
    {
        var device = CreateDevice();
        device.HandleCommand("step-1", "Wait", NoArgs);

        var events = device.Tick(TimeSpan.FromSeconds(1));

        Assert.Contains(events, e => e is TaskCompletedEvent { StepId: "step-1" });
        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
        Assert.Equal(DeviceState.Idle, device.State);
        Assert.False(device.IsBusy);
    }

    [Fact]
    public void Tick_BeforeDurationElapsed_KeepsBusy()
    {
        var device = CreateDevice();
        device.HandleCommand("step-1", "Wait", NoArgs);

        var events = device.Tick(TimeSpan.FromMilliseconds(400));

        Assert.DoesNotContain(events, e => e is TaskCompletedEvent);
        Assert.Equal(DeviceState.Busy, device.State);
    }

    [Fact]
    public void Tick_ScheduledFault_EmitsFailedAndEntersFaultState()
    {
        var device = CreateDevice(new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 1 });
        device.HandleCommand("step-1", "Wait", NoArgs);

        var events = device.Tick(TimeSpan.FromSeconds(1));

        Assert.Contains(events, e => e is TaskFailedEvent { StepId: "step-1", ErrorCode: "SCHEDULED_FAULT" });
        Assert.Equal(DeviceState.Fault, device.State);
    }

    [Fact]
    public void HandleCommand_InFaultState_IsRejectedUntilCleared()
    {
        var device = CreateDevice(new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 1 });
        device.HandleCommand("step-1", "Wait", NoArgs);
        device.Tick(TimeSpan.FromSeconds(1));

        var rejected = device.HandleCommand("step-2", "Wait", NoArgs);
        var cleared = device.ClearFault();

        Assert.False(rejected.Accepted);
        Assert.Equal("DEVICE_FAULT", rejected.ErrorCode);
        Assert.True(cleared);
        Assert.Equal(DeviceState.Idle, device.State);
    }

    [Fact]
    public void Tick_EmitsPeriodicStatusReportAcrossStates_AndResetsTimerOnStateTransitions()
    {
        var device = new FakeDevice(
            new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 1 }, () => 1.0),
            new SimulationParameters { StatusReportIntervalSeconds = 5 })
        {
            WaitDuration = TimeSpan.FromSeconds(12),
        };

        // 1. Idle 态：4.9s 不上报，满 5.0s 上报第 1 次
        Assert.Empty(device.Tick(TimeSpan.FromSeconds(4.9)));
        var firstIdle = device.Tick(TimeSpan.FromSeconds(0.1));
        Assert.Contains(firstIdle, e => e is DeviceStatusChangedEvent { Status.State: DeviceState.Idle });

        // 2. 推进 4.0s 后下发命令进入 Busy：应重置计时器
        Assert.Empty(device.Tick(TimeSpan.FromSeconds(4.0)));
        Assert.True(device.HandleCommand("step-1", "Wait", NoArgs).Accepted);

        // Busy 态下 4.9s 不应上报（证明 HandleCommand 重置了计时器）
        Assert.Empty(device.Tick(TimeSpan.FromSeconds(4.9)));
        // 满 5.0s 上报 Busy 周期状态
        var busyReport = device.Tick(TimeSpan.FromSeconds(0.1));
        Assert.Contains(busyReport, e => e is DeviceStatusChangedEvent { Status.State: DeviceState.Busy });

        // 3. 剩余 7.0s 一次性完成并注入故障进入 Fault：事件驱动上报应重置计时器，且不重复上报
        var failEvents = device.Tick(TimeSpan.FromSeconds(7.0));
        Assert.Contains(failEvents, e => e is TaskFailedEvent);
        Assert.Single(failEvents.OfType<DeviceStatusChangedEvent>());
        Assert.Equal(DeviceState.Fault, device.State);

        // Fault 态下 4.9s 不上报，满 5.0s 上报 Fault 周期状态
        Assert.Empty(device.Tick(TimeSpan.FromSeconds(4.9)));
        var faultReport = device.Tick(TimeSpan.FromSeconds(0.1));
        Assert.Contains(faultReport, e => e is DeviceStatusChangedEvent { Status.State: DeviceState.Fault });

        // 4. 推进 4.0s 后 ClearFault 应重置计时器
        Assert.Empty(device.Tick(TimeSpan.FromSeconds(4.0)));
        Assert.True(device.ClearFault());
        Assert.Empty(device.Tick(TimeSpan.FromSeconds(4.9)));
        Assert.Contains(device.Tick(TimeSpan.FromSeconds(0.1)), e => e is DeviceStatusChangedEvent { Status.State: DeviceState.Idle });

        // 5. 推进 4.0s 后 ResetToDefault 应重置计时器
        Assert.Empty(device.Tick(TimeSpan.FromSeconds(4.0)));
        device.ResetToDefault();
        Assert.Empty(device.Tick(TimeSpan.FromSeconds(4.9)));
        Assert.Contains(device.Tick(TimeSpan.FromSeconds(0.1)), e => e is DeviceStatusChangedEvent { Status.State: DeviceState.Idle });
    }
}
