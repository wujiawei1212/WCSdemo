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

    [Fact]
    public void IdleOffStation_DrainsStandbyBattery_AtOnePercentPerMinute()
    {
        // 1. 离桩空闲：按默认 1.0%/min 在 60s 内扣减 1.0%
        var shuttle = CreateShuttle(column: 1, battery: 80);
        for (var i = 0; i < 60; i++)
            shuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(79.0, shuttle.BatteryLevel, 6);

        // 2. 参数设为 0 时关闭待机耗电
        var zeroDrainShuttle = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1, Layer: 1, InitialBattery: 80),
            Grid(),
            new SimulationParameters { StandbyBatteryDrainPerMinute = 0 },
            new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0));
        zeroDrainShuttle.Tick(TimeSpan.FromSeconds(60));
        Assert.Equal(80.0, zeroDrainShuttle.BatteryLevel, 6);

        // 3. 在充电桩且满电（FullyCharged）不扣待机耗电
        var fullOnCharger = CreateShuttle(column: 4, battery: 95);
        fullOnCharger.Tick(TimeSpan.FromSeconds(60));
        Assert.Equal(DeviceState.Idle, fullOnCharger.State);
        Assert.Equal(ChargingState.FullyCharged, fullOnCharger.ChargingState);
        Assert.Equal(95.0, fullOnCharger.BatteryLevel, 6);

        // 4. Busy 期间不叠加待机耗电（仅在任务完成时扣减移动耗电：3 格 × 0.2 = 0.6）
        var busyShuttle = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1, Layer: 1, InitialBattery: 80),
            Grid(),
            new SimulationParameters { TravelSecondsPerCell = 20.0, StandbyBatteryDrainPerMinute = 1.0 },
            new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0));
        Assert.True(busyShuttle.HandleCommand("step-1", "MoveTo", Args(2, 4)).Accepted);
        busyShuttle.Tick(TimeSpan.FromSeconds(59));
        Assert.Equal(DeviceState.Busy, busyShuttle.State);
        Assert.Equal(80.0, busyShuttle.BatteryLevel, 6);
        busyShuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(79.4, busyShuttle.BatteryLevel, 6);

        // 5. Fault 态不扣待机耗电
        var faultShuttle = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1, Layer: 1, InitialBattery: 80),
            Grid(),
            new SimulationParameters(),
            new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 1 }, () => 1.0));
        Assert.True(faultShuttle.HandleCommand("step-fail", "MoveTo", Args(2, 2)).Accepted);
        faultShuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(DeviceState.Fault, faultShuttle.State);
        var batteryAtFault = faultShuttle.BatteryLevel;
        faultShuttle.Tick(TimeSpan.FromSeconds(60));
        Assert.Equal(batteryAtFault, faultShuttle.BatteryLevel, 6);

        // 6. 在提升机轿厢内（InHoist）不扣待机耗电
        var hoistLayout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 2),
            [
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1, Layer: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1, Layer: 1, InitialBattery: 80),
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 2, Column: 2, Layer: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = new GridSpec
            {
                Cells =
                [
                    new(1, 1, 1, GridCellType.HoistAccess, [GridDirection.South, GridDirection.East]),
                    new(1, 1, 2, GridCellType.ChargingStation, [GridDirection.South, GridDirection.West]),
                    new(1, 2, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
                    new(1, 2, 2, GridCellType.Conveyor, [GridDirection.North, GridDirection.West]),
                    new(2, 1, 1, GridCellType.HoistAccess, [GridDirection.South, GridDirection.East]),
                    new(2, 1, 2, GridCellType.ChargingStation, [GridDirection.South, GridDirection.West]),
                    new(2, 2, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
                    new(2, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
                ],
            },
        };
        var hoistGrid = GridMapBuilder.Build(hoistLayout);
        var world = new SimulationWorld(hoistGrid);
        var noFaults = new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);
        var lift = new LiftSimulator(hoistLayout.Devices[0], new SimulationParameters(), noFaults, world);
        var hoistShuttle = new ShuttleSimulator(hoistLayout.Devices[1], hoistGrid, new SimulationParameters(), noFaults, world);
        world.Register(lift);
        world.Register(hoistShuttle);

        Assert.True(hoistShuttle.HandleCommand("enter-1", "EnterHoist",
            JsonSerializer.SerializeToElement(new { hoistId = "LIFT-01" })).Accepted);
        hoistShuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.True(hoistShuttle.InHoist);
        var batteryInHoist = hoistShuttle.BatteryLevel;
        hoistShuttle.Tick(TimeSpan.FromSeconds(60));
        Assert.Equal(batteryInHoist, hoistShuttle.BatteryLevel, 6);
    }

    [Fact]
    public void IdleShuttle_EmitsPeriodicStatusReport_EveryStatusReportIntervalSeconds()
    {
        var shuttle = CreateShuttle(column: 1, battery: 80);

        // 4.9s 不上报
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(4.9)));

        // 累计满 5.0s 上报第 1 次（且携带更新后的待机耗电电量）
        var first = shuttle.Tick(TimeSpan.FromSeconds(0.1));
        var firstStatus = Assert.Single(first.OfType<DeviceStatusChangedEvent>());
        Assert.Equal(DeviceState.Idle, firstStatus.Status.State);
        Assert.True(firstStatus.Status.BatteryLevel < 80.0);

        // 再推进 4.9s 不上报，累计 10.0s 上报第 2 次
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(4.9)));
        var second = shuttle.Tick(TimeSpan.FromSeconds(0.1));
        Assert.Single(second.OfType<DeviceStatusChangedEvent>());

        // 推进 4.0s 后下发任务并完成：事件驱动 StatusReport 应重置周期计时器
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(4.0)));
        Assert.True(shuttle.HandleCommand("step-1", "MoveTo", Args(2, 2)).Accepted);
        var done = shuttle.Tick(TimeSpan.FromSeconds(1.0));
        Assert.Single(done.OfType<DeviceStatusChangedEvent>());

        // 任务完成后 4.9s 内不应触发周期上报，满 5.0s 才触发
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(4.9)));
        var afterReset = shuttle.Tick(TimeSpan.FromSeconds(0.1));
        Assert.Single(afterReset.OfType<DeviceStatusChangedEvent>());
    }

    [Fact]
    public void ChargingShuttle_StopCharging_TransitionsToIdleAndSuppressesAutoResumeUntilLeavingStation()
    {
        var shuttle = CreateShuttle(column: 4, battery: 50);

        // 在充电桩上进入充电态
        shuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(DeviceState.Charging, shuttle.State);
        Assert.Equal(ChargingState.Charging, shuttle.ChargingState);
        var batteryAtStop = shuttle.BatteryLevel;

        // 主动停止充电：切回 Idle + NotCharging
        Assert.True(shuttle.StopCharging());
        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(ChargingState.NotCharging, shuttle.ChargingState);
        // 重复调用返回 false（幂等）
        Assert.False(shuttle.StopCharging());

        // 留在充电桩上推进 10s：不自动恢复充电，且停在桩上不扣待机耗电
        for (var i = 0; i < 10; i++)
            shuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(ChargingState.NotCharging, shuttle.ChargingState);
        Assert.Equal(batteryAtStop, shuttle.BatteryLevel, 6);

        // 驶离充电桩后重新返回充电桩：应自动恢复充电
        Assert.True(shuttle.HandleCommand("leave-1", "MoveTo", Args(2, 3)).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(new Position(2, 3, 1), shuttle.CurrentPosition);

        Assert.True(shuttle.HandleCommand("return-1", "MoveTo", Args(2, 4)).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(new Position(2, 4, 1), shuttle.CurrentPosition);

        var resumeEvents = shuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.Contains(resumeEvents, e => e is DeviceStatusChangedEvent);
        Assert.Equal(DeviceState.Charging, shuttle.State);
        Assert.Equal(ChargingState.Charging, shuttle.ChargingState);

        // 复位后同样清除抑制状态
        Assert.True(shuttle.StopCharging());
        shuttle.ResetToDefault();
        shuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(DeviceState.Charging, shuttle.State);

        // 在桩上尚未进入 Charging（待充）时直接 StopCharging 同样生效并抑制后续自动充电
        var waitingOnCharger = CreateShuttle(column: 4, battery: 50);
        Assert.Equal(DeviceState.Idle, waitingOnCharger.State);
        Assert.True(waitingOnCharger.StopCharging());
        waitingOnCharger.Tick(TimeSpan.FromSeconds(10));
        Assert.Equal(DeviceState.Idle, waitingOnCharger.State);
        Assert.Equal(ChargingState.NotCharging, waitingOnCharger.ChargingState);
        Assert.Equal(50.0, waitingOnCharger.BatteryLevel, 6);
    }
}
