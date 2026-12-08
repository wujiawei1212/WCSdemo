using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class LayoutValidatorTests
{
    [Fact]
    public void Validate_LocationOnlyReachableByTraversingHoistAccessOnSameLayer_ThrowsInvalidDataException()
    {
        // 2×3×2 布局：第 1 层 Conveyor 在 (1,1)，HoistAccess 在 (1,2)，Location 在 (1,3)
        // 第 1 层 Row 2 的 (2,2) 与 (2,3) 断开，使 (1,3) 只能通过同层横穿 (1,2) HoistAccess 到达
        var cells = new List<GridCellSpec>
        {
            // Layer 1
            new(1, 1, 1, GridCellType.Conveyor, [GridDirection.East, GridDirection.South]),
            new(1, 1, 2, GridCellType.HoistAccess, [GridDirection.West, GridDirection.East]),
            new(1, 1, 3, GridCellType.Location, [GridDirection.West, GridDirection.South]),
            new(1, 2, 1, GridCellType.ChargingStation, [GridDirection.North, GridDirection.East]),
            new(1, 2, 2, GridCellType.Aisle, [GridDirection.West]),
            new(1, 2, 3, GridCellType.Aisle, [GridDirection.North]),

            // Layer 2
            new(2, 1, 1, GridCellType.Aisle, [GridDirection.East, GridDirection.South]),
            new(2, 1, 2, GridCellType.HoistAccess, [GridDirection.West, GridDirection.East]),
            new(2, 1, 3, GridCellType.Location, [GridDirection.West, GridDirection.South]),
            new(2, 2, 1, GridCellType.ChargingStation, [GridDirection.North, GridDirection.East]),
            new(2, 2, 2, GridCellType.Aisle, [GridDirection.West, GridDirection.East]),
            new(2, 2, 3, GridCellType.Aisle, [GridDirection.North, GridDirection.West]),
        };

        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 3, 2),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1, Layer: 1),
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 1, Column: 1, Layer: 1),
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 2, Layer: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = new GridSpec { Cells = cells },
        };

        var ex = Assert.Throws<InvalidDataException>(() => LayoutValidator.Validate(layout));
        Assert.Contains("库位不可达", ex.Message);
        Assert.Contains("L1-R1-C3", ex.Message);
    }

    [Fact]
    public void Validate_HoistAccessWithoutNonHoistNeighbor_ThrowsInvalidDataException()
    {
        // (1,1) 与 (1,2) 均为 HoistAccess，且 (1,1) 仅向东连到 (1,2)（无任何非 HoistAccess 邻格）
        var cells = new List<GridCellSpec>
        {
            new(1, 1, 1, GridCellType.HoistAccess, [GridDirection.East]),
            new(1, 1, 2, GridCellType.HoistAccess, [GridDirection.West, GridDirection.South]),
            new(1, 1, 3, GridCellType.ChargingStation, [GridDirection.South]),
            new(1, 2, 1, GridCellType.Conveyor, [GridDirection.East]),
            new(1, 2, 2, GridCellType.Aisle, [GridDirection.North, GridDirection.West, GridDirection.East]),
            new(1, 2, 3, GridCellType.Location, [GridDirection.North, GridDirection.West]),
        };

        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 3, 1),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 2, Layer: 1),
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 2, Column: 1, Layer: 1),
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1, Layer: 1),
                new DeviceSpec("LIFT-02", DeviceType.Lift, 5302, Row: 1, Column: 2, Layer: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = new GridSpec { Cells = cells },
        };

        var ex = Assert.Throws<InvalidDataException>(() => LayoutValidator.Validate(layout));
        Assert.Contains("非井道口邻格", ex.Message);
        Assert.Contains("L1-R1-C1", ex.Message);
    }

    [Fact]
    public void Validate_StandbyBatteryDrainPerMinute_AcceptsZeroAndPositive()
    {
        var layoutZero = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 3, 1),
            [new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1, Layer: 1)],
            Array.Empty<ChargingStationSpec>())
        {
            Simulation = new SimulationParameters { StandbyBatteryDrainPerMinute = 0 },
        };

        Assert.NotNull(LayoutValidator.Validate(layoutZero));

        var layoutPositive = layoutZero with
        {
            Simulation = new SimulationParameters { StandbyBatteryDrainPerMinute = 2.5 },
        };

        Assert.NotNull(LayoutValidator.Validate(layoutPositive));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Validate_InvalidStandbyBatteryDrainPerMinute_ThrowsInvalidDataException(double invalidRate)
    {
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 3, 1),
            [new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1, Layer: 1)],
            Array.Empty<ChargingStationSpec>())
        {
            Simulation = new SimulationParameters { StandbyBatteryDrainPerMinute = invalidRate },
        };

        Assert.Throws<InvalidDataException>(() => LayoutValidator.Validate(layout));
    }
}
