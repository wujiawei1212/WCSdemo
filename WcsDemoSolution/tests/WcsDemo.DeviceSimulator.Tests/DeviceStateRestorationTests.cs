using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Persistence;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public sealed class DeviceStateRestorationTests
{
    [Fact]
    public void CreateWithRestoredDevices_RestoresShuttleLiftConveyorAndHoistBinding()
    {
        var layout = CreateMultiLayerLayout();
        var faultInjector = new FaultInjector();

        IReadOnlyList<DeviceRuntimeSnapshot> snapshots =
        [
            new DeviceRuntimeSnapshot(
                DeviceId: "LIFT-01",
                DeviceType: DeviceType.Lift,
                State: DeviceState.Busy, // Busy 重启后必须规范化为 Idle
                Position: new Position(99, 99, 2), // Row/Col 锁定布局坐标，仅恢复 Layer=2
                HasCargo: false),
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-01",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Busy,
                Position: new Position(1, 1, 1), // 在轿厢内时应强制对齐提升机坐标 (1,4,2)
                BatteryLevel: 54.25,
                ChargingState: ChargingState.Charging,
                IsLoaded: true,
                InHoist: true,
                HoistId: "LIFT-01",
                ChargingSuppressedAtStation: true),
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-02",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Charging,
                Position: new Position(1, 3, 1), // 位于 1 层充电桩
                BatteryLevel: 42.0,
                ChargingState: ChargingState.Charging,
                IsLoaded: false,
                InHoist: false,
                HoistId: null,
                ChargingSuppressedAtStation: false),
            new DeviceRuntimeSnapshot(
                DeviceId: "CONVEYOR-01",
                DeviceType: DeviceType.Conveyor,
                State: DeviceState.Fault,
                Position: new Position(99, 99, 2), // 锁定布局坐标 (1,1,1)
                IsLoaded: true),
        ];

        var bindings = DeviceFactory.Create(layout, faultInjector, snapshots);

        var lift = Assert.IsType<LiftSimulator>(bindings["LIFT-01"].Device);
        var shuttle1 = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-01"].Device);
        var shuttle2 = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-02"].Device);
        var conveyor = Assert.IsType<ConveyorSimulator>(bindings["CONVEYOR-01"].Device);

        // 1. 提升机：层位恢复为 2，平面坐标保持布局 (1,4)，Busy -> Idle
        Assert.Equal(DeviceState.Idle, lift.State);
        Assert.Equal(new Position(1, 4, 2), lift.CurrentPosition);
        Assert.False(lift.HasCargo);

        // 2. 轿厢内穿梭车：对齐提升机坐标、保持载货与电量、SimulationWorld 绑定生效
        Assert.Equal(DeviceState.Idle, shuttle1.State);
        Assert.Equal(new Position(1, 4, 2), shuttle1.CurrentPosition);
        Assert.Equal(54.25, shuttle1.BatteryLevel);
        Assert.True(shuttle1.IsLoaded);
        Assert.True(shuttle1.InHoist);
        Assert.Equal("LIFT-01", shuttle1.HoistId);
        Assert.Equal(ChargingState.NotCharging, shuttle1.ChargingState);

        // 验证提升机重新绑定有效：提升机移至 1 层时，轿厢内穿梭车随之同步至 1 层
        var liftCmd = lift.HandleCommand("step-lift-down", "MoveTo", JsonDocument.Parse("""{"layer":1}""").RootElement);
        Assert.True(liftCmd.Accepted);
        lift.Tick(TimeSpan.FromSeconds(10));
        Assert.Equal(new Position(1, 4, 1), lift.CurrentPosition);
        Assert.Equal(new Position(1, 4, 1), shuttle1.CurrentPosition);

        // 3. 充电桩穿梭车：保留 Charging 状态与电量
        Assert.Equal(DeviceState.Charging, shuttle2.State);
        Assert.Equal(ChargingState.Charging, shuttle2.ChargingState);
        Assert.Equal(new Position(1, 3, 1), shuttle2.CurrentPosition);
        Assert.Equal(42.0, shuttle2.BatteryLevel);

        // 4. 输送线：保留 Fault 与 IsLoaded，坐标锁定布局 (1,1,1)
        Assert.Equal(DeviceState.Fault, conveyor.State);
        Assert.True(conveyor.IsLoaded);
        Assert.Equal(new Position(1, 1, 1), conveyor.CurrentPosition);
    }

    [Fact]
    public void CreateWithRestoredDevices_SafelyDowngradesInvalidHoistAndOutOfBoundsSnapshots()
    {
        var layout = CreateMultiLayerLayout();
        var faultInjector = new FaultInjector();

        IReadOnlyList<DeviceRuntimeSnapshot> snapshots =
        [
            new DeviceRuntimeSnapshot(
                DeviceId: "LIFT-01",
                DeviceType: DeviceType.Lift,
                State: DeviceState.Idle,
                Position: new Position(1, 4, 99), // 层越界 -> 回退初始层 1
                HasCargo: true), // 提升机已载货 -> 禁止同时绑定穿梭车
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-01",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Idle,
                Position: new Position(1, 4, 1), // 声称在有货的 LIFT-01 轿厢内 -> 应降级退至非井道邻格
                BatteryLevel: double.NaN, // 非法电量 -> 回退初始电量 85
                InHoist: true,
                HoistId: "LIFT-01"),
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-02",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Charging, // 退回邻格 (1,3,1) 恰为充电桩且电量钳位至 100，将收敛为 Idle + FullyCharged
                Position: new Position(1, 4, 1), // 非轿厢却落在 HoistAccess -> 应退至非井道邻格 (1,3,1)
                BatteryLevel: 150.0, // 超界电量 -> 钳位 100
                ChargingState: ChargingState.Charging,
                InHoist: false),
        ];

        var bindings = DeviceFactory.Create(layout, faultInjector, snapshots);

        var lift = Assert.IsType<LiftSimulator>(bindings["LIFT-01"].Device);
        var shuttle1 = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-01"].Device);
        var shuttle2 = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-02"].Device);

        Assert.Equal(new Position(1, 4, 1), lift.CurrentPosition);
        Assert.True(lift.HasCargo);

        Assert.False(shuttle1.InHoist);
        Assert.Null(shuttle1.HoistId);
        Assert.Equal(85.0, shuttle1.BatteryLevel);
        Assert.False(layout.GridMap!.IsHoistAccess(
            shuttle1.CurrentPosition.Layer, shuttle1.CurrentPosition.Row, shuttle1.CurrentPosition.Column));

        Assert.False(shuttle2.InHoist);
        Assert.Equal(100.0, shuttle2.BatteryLevel);
        Assert.False(layout.GridMap!.IsHoistAccess(
            shuttle2.CurrentPosition.Layer, shuttle2.CurrentPosition.Row, shuttle2.CurrentPosition.Column));
        Assert.Equal(DeviceState.Idle, shuttle2.State);
        Assert.Equal(ChargingState.FullyCharged, shuttle2.ChargingState);
    }

    [Fact]
    public void CreateWithRestoredDevices_OffChargingStationDowngradesChargingAndClearsSuppression()
    {
        var layout = CreateMultiLayerLayout();
        var faultInjector = new FaultInjector();

        IReadOnlyList<DeviceRuntimeSnapshot> snapshots =
        [
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-01",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Charging,
                Position: new Position(1, 2, 1), // 位于 Aisle（非充电桩格）
                BatteryLevel: 50.0,
                ChargingState: ChargingState.Charging,
                ChargingSuppressedAtStation: true),
        ];

        var bindings = DeviceFactory.Create(layout, faultInjector, snapshots);
        var shuttle = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-01"].Device);

        Assert.Equal(new Position(1, 2, 1), shuttle.CurrentPosition);
        Assert.Equal(50.0, shuttle.BatteryLevel);
        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(ChargingState.NotCharging, shuttle.ChargingState);
        Assert.False(shuttle.CaptureRuntimeState().ChargingSuppressedAtStation);
    }

    [Fact]
    public void CreateWithRestoredDevices_IgnoresNullOrEmptyIdEntriesAndFallsBackWhenPositionIsNull()
    {
        var layout = CreateMultiLayerLayout();
        var faultInjector = new FaultInjector();

        IReadOnlyList<DeviceRuntimeSnapshot> snapshots =
        [
            null!,
            new DeviceRuntimeSnapshot(
                DeviceId: string.Empty,
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Idle,
                Position: new Position(1, 3, 1)),
            new DeviceRuntimeSnapshot(
                DeviceId: "   ",
                DeviceType: DeviceType.Lift,
                State: DeviceState.Idle,
                Position: new Position(1, 4, 2)),
            new DeviceRuntimeSnapshot(
                DeviceId: "LIFT-01",
                DeviceType: DeviceType.Lift,
                State: DeviceState.Idle,
                Position: null!,
                HasCargo: true),
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-01",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Idle,
                Position: null!,
                BatteryLevel: 65.0),
            new DeviceRuntimeSnapshot(
                DeviceId: "CONVEYOR-01",
                DeviceType: DeviceType.Conveyor,
                State: DeviceState.Fault,
                Position: null!,
                IsLoaded: true),
        ];

        var bindings = DeviceFactory.Create(layout, faultInjector, snapshots);

        var lift = Assert.IsType<LiftSimulator>(bindings["LIFT-01"].Device);
        var shuttle1 = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-01"].Device);
        var conveyor = Assert.IsType<ConveyorSimulator>(bindings["CONVEYOR-01"].Device);

        Assert.Equal(new Position(1, 4, 1), lift.CurrentPosition);
        Assert.True(lift.HasCargo);
        Assert.Equal(new Position(1, 2, 1), shuttle1.CurrentPosition);
        Assert.Equal(65.0, shuttle1.BatteryLevel);
        Assert.Equal(new Position(1, 1, 1), conveyor.CurrentPosition);
        Assert.True(conveyor.IsLoaded);
        Assert.Equal(DeviceState.Fault, conveyor.State);
    }

    [Fact]
    public void CreateWithRestoredDevices_PreservesChargingSuppressedAtStation()
    {
        var layout = CreateMultiLayerLayout();
        var faultInjector = new FaultInjector();

        IReadOnlyList<DeviceRuntimeSnapshot> snapshots =
        [
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-02",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Idle,
                Position: new Position(1, 3, 1), // 在充电桩格但充电已被抑制
                BatteryLevel: 60.0,
                ChargingState: ChargingState.NotCharging,
                ChargingSuppressedAtStation: true),
        ];

        var bindings = DeviceFactory.Create(layout, faultInjector, snapshots);
        var shuttle = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-02"].Device);

        // Tick 推进后应保持 Idle + NotCharging，不会自动重新开始充电
        shuttle.Tick(TimeSpan.FromSeconds(2));
        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(ChargingState.NotCharging, shuttle.ChargingState);
        Assert.Equal(60.0, shuttle.BatteryLevel);

        var captured = shuttle.CaptureRuntimeState();
        Assert.True(captured.ChargingSuppressedAtStation);
    }

    private static SimulatorLayout CreateMultiLayerLayout()
    {
        var cells = new List<GridCellSpec>();
        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new GridCellSpec(layer, 1, 1, layer == 1 ? GridCellType.Conveyor : GridCellType.Location, [GridDirection.East]));
            cells.Add(new GridCellSpec(layer, 1, 2, GridCellType.Aisle, [GridDirection.West, GridDirection.East]));
            cells.Add(new GridCellSpec(layer, 1, 3, GridCellType.ChargingStation, [GridDirection.West, GridDirection.East]));
            cells.Add(new GridCellSpec(layer, 1, 4, GridCellType.HoistAccess, [GridDirection.West]));
        }

        return LayoutValidator.NormalizeAndValidate(new SimulatorLayout(
            Version: 1,
            Warehouse: new WarehouseSpec(Rows: 1, Columns: 4, Layers: 2),
            Devices:
            [
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 1, Column: 1, Layer: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 2, Layer: 1, InitialBattery: 85),
                new DeviceSpec("SHUTTLE-02", DeviceType.Shuttle, 5102, Row: 1, Column: 2, Layer: 2, InitialBattery: 90),
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 4, Layer: 1),
            ],
            ChargingStations:
            [
                new ChargingStationSpec(1, 3, 1),
                new ChargingStationSpec(2, 3, 1),
            ])
        {
            Grid = new GridSpec { Cells = cells },
            Simulation = new SimulationParameters
            {
                LiftSecondsPerLayer = 0.5,
                StandbyBatteryDrainPerMinute = 0,
            },
        });
    }
}
