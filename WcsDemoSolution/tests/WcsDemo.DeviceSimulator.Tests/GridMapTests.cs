using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class GridMapTests
{
    private static SimulatorLayout Layout(GridSpec? grid, params DeviceSpec[] devices) =>
        new(1, new WarehouseSpec(3, 4, 1), devices, Array.Empty<ChargingStationSpec>()) { Grid = grid };

    [Fact]
    public void NoGrid_UsesCompatibleDefaultGrid()
    {
        var layout = Layout(null,
            new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1));

        var map = GridMapBuilder.Build(layout);

        Assert.Equal(GridCellType.Location, map.Get(1, 2, 3).Type);
        Assert.True(map.CanMove(new Position(2, 1, 1), new Position(2, 2, 1)));
        Assert.False(map.CanMove(new Position(2, 1, 1), new Position(1, 1, 1)));
    }

    [Fact]
    public void GridOverride_AppliesTypeAndConnections()
    {
        var grid = new GridSpec
        {
            DefaultType = GridCellType.Location,
            DefaultConnectivity = [GridDirection.East, GridDirection.West],
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Location,
                    [GridDirection.West, GridDirection.East]),
                new GridCellSpec(1, 1, 3, GridCellType.ChargingStation, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 3, 1),
            [
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 2),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var map = GridMapBuilder.Build(layout);

        Assert.Equal(GridCellType.HoistAccess, map.Get(1, 1, 1).Type);
        Assert.True(map.CanMove(new Position(1, 1, 1), new Position(1, 2, 1)));
        Assert.Equal(new[] { new ChargingStationSpec(1, 3, 1) }, map.ChargingStations);
    }

    [Fact]
    public void AsymmetricConnection_IsRejected()
    {
        // 桩位数量、特殊格与可达性均合法，唯一问题是 (1,1) 与 (1,2) 的联通不对称。
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.Aisle, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Aisle, [GridDirection.East]),
                new GridCellSpec(1, 1, 3, GridCellType.ChargingStation, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 3, 1),
            [new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1)],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
    }

    [Fact]
    public void FindPath_ReturnsShortestPathAndHonorsBlockedCells()
    {
        var layout = Layout(null,
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1));
        var map = GridMapBuilder.Build(layout);

        var path = map.FindPath(new Position(2, 1, 1), new Position(2, 4, 1));
        Assert.NotNull(path);
        Assert.Equal(4, path!.Count);

        var blocked = map.FindPath(
            new Position(2, 1, 1), new Position(2, 4, 1),
            p => p.Column == 3);
        Assert.Null(blocked);
    }

    [Fact]
    public void GridWithoutChargingStationOnLayer_IsRejected()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Aisle, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 2, 1),
            [
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 2),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
    }

    [Fact]
    public void HoistAccessWithoutLift_IsRejected()
    {
        // 1×4×1：C1 有提升机及其井道口，C4 的井道口没有对应提升机（反向校验应拒绝）。
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Aisle,
                    [GridDirection.East, GridDirection.West]),
                new GridCellSpec(1, 1, 3, GridCellType.ChargingStation,
                    [GridDirection.East, GridDirection.West]),
                new GridCellSpec(1, 1, 4, GridCellType.HoistAccess, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 4, 1),
            [new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1)],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var exception = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));

        Assert.Contains("L1-R1-C4", exception.Message);
        Assert.Contains("无对应提升机", exception.Message);
    }

    [Fact]
    public void MultipleChargingStationsOnSameLayer_IsAllowed()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.ChargingStation, [GridDirection.West, GridDirection.East]),
                new GridCellSpec(1, 1, 3, GridCellType.ChargingStation, [GridDirection.West, GridDirection.East]),
                new GridCellSpec(1, 1, 4, GridCellType.Location, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 4, 1),
            [
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 2),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var map = GridMapBuilder.Build(layout);

        Assert.Equal(2, map.ChargingStations.Count);
        Assert.Contains(new ChargingStationSpec(1, 2, 1), map.ChargingStations);
        Assert.Contains(new ChargingStationSpec(1, 3, 1), map.ChargingStations);
    }

    [Fact]
    public void DuplicateChargingStationCoordinatesInGrid_IsRejected()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.ChargingStation, [GridDirection.West]),
                new GridCellSpec(1, 1, 2, GridCellType.ChargingStation, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 2, 1),
            [new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1)],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var ex = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
        Assert.Contains("重复", ex.Message);
    }

    [Fact]
    public void ConveyorInInterior_IsRejected()
    {
        var cells = new List<GridCellSpec>
        {
            new(1, 1, 1, GridCellType.ChargingStation, [GridDirection.East, GridDirection.South]),
            new(1, 1, 2, GridCellType.Aisle, [GridDirection.West, GridDirection.East, GridDirection.South]),
            new(1, 1, 3, GridCellType.Aisle, [GridDirection.West, GridDirection.South]),
            new(1, 2, 1, GridCellType.Aisle, [GridDirection.North, GridDirection.East, GridDirection.South]),
            new(1, 2, 2, GridCellType.Conveyor, [GridDirection.North, GridDirection.East, GridDirection.South, GridDirection.West]),
            new(1, 2, 3, GridCellType.Aisle, [GridDirection.North, GridDirection.West, GridDirection.South]),
            new(1, 3, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
            new(1, 3, 2, GridCellType.Location, [GridDirection.North, GridDirection.West, GridDirection.East]),
            new(1, 3, 3, GridCellType.Location, [GridDirection.North, GridDirection.West]),
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(3, 3, 1),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 2, Layer: 1),
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 2, Column: 2, Layer: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = new GridSpec { Cells = cells },
        };

        var ex = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
        Assert.Contains("边界", ex.Message);
    }

    [Fact]
    public void ConveyorOnSecondLayer_IsRejected()
    {
        var cells = new List<GridCellSpec>
        {
            new(1, 1, 1, GridCellType.HoistAccess, [GridDirection.East, GridDirection.South]),
            new(1, 1, 2, GridCellType.ChargingStation, [GridDirection.West, GridDirection.South]),
            new(1, 2, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
            new(1, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
            new(2, 1, 1, GridCellType.HoistAccess, [GridDirection.East, GridDirection.South]),
            new(2, 1, 2, GridCellType.ChargingStation, [GridDirection.West, GridDirection.South]),
            new(2, 2, 1, GridCellType.Conveyor, [GridDirection.North, GridDirection.East]),
            new(2, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 2),
            [
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1, Layer: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 2, Layer: 1),
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 2, Column: 1, Layer: 2),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = new GridSpec { Cells = cells },
        };

        var ex = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
        Assert.Contains("第 1 层", ex.Message);
    }

    [Fact]
    public void ConveyorDeviceWithoutConveyorCell_IsRejected()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.ChargingStation, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Aisle, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 2, 1),
            [new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 1, Column: 2, Layer: 1)],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var ex = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
        Assert.Contains("输送线格", ex.Message);
    }

    [Fact]
    public void ConveyorCellWithoutConveyorDevice_IsRejected()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.ChargingStation, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Conveyor, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 2, 1),
            [new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1, Layer: 1)],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var ex = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
        Assert.Contains("无对应输送线设备", ex.Message);
    }

    [Fact]
    public void SingleLayerWithoutLift_WithLayer1BoundaryConveyor_ReachabilityPasses()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.ChargingStation, [GridDirection.East, GridDirection.South]),
                new GridCellSpec(1, 1, 2, GridCellType.Location, [GridDirection.West, GridDirection.South]),
                new GridCellSpec(1, 2, 1, GridCellType.Conveyor, [GridDirection.North, GridDirection.East]),
                new GridCellSpec(1, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 1),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1, Layer: 1),
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 2, Column: 1, Layer: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var map = GridMapBuilder.Build(layout);

        Assert.True(map.IsConveyor(new Position(2, 1, 1)));
        Assert.False(map.IsConveyor(new Position(1, 1, 1)));
        Assert.Equal([new Position(2, 1, 1)], map.ConveyorCells);
    }

    [Fact]
    public void SingleLayerWithoutLift_UnreachableLocationFromConveyor_IsRejected()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.Conveyor, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.ChargingStation, [GridDirection.West]),
                new GridCellSpec(1, 1, 3, GridCellType.Location, Array.Empty<GridDirection>()),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 3, 1),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 2, Layer: 1),
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 1, Column: 1, Layer: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var ex = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
        Assert.Contains("库位不可达", ex.Message);
    }

    [Fact]
    public void DuplicateConveyorDevicesAtSamePosition_IsRejected()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.ChargingStation, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Conveyor, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 2, 1),
            [
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 1, Column: 2, Layer: 1),
                new DeviceSpec("CONVEYOR-02", DeviceType.Conveyor, 5202, Row: 1, Column: 2, Layer: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var ex = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
        Assert.Contains("同一格", ex.Message);
    }

    [Fact]
    public void IsolatedConveyorCell_IsRejected()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.ChargingStation, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Aisle, [GridDirection.West]),
                new GridCellSpec(1, 1, 3, GridCellType.Conveyor, Array.Empty<GridDirection>()),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 3, 1),
            [new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 1, Column: 3, Layer: 1)],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var ex = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
        Assert.Contains("至少有一个联通方向", ex.Message);
    }

    [Fact]
    public void MultiLayerWithLayer1ConveyorAndNoLift_UpperLayerLocationsUnreachable_IsRejected()
    {
        var cells = new List<GridCellSpec>
        {
            // 第 1 层：有边界输送线且本层联通
            new(1, 1, 1, GridCellType.ChargingStation, [GridDirection.East, GridDirection.South]),
            new(1, 1, 2, GridCellType.Location, [GridDirection.West, GridDirection.South]),
            new(1, 2, 1, GridCellType.Conveyor, [GridDirection.North, GridDirection.East]),
            new(1, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),

            // 第 2 层：本层联通但无任何提升机井道口与第 1 层相连
            new(2, 1, 1, GridCellType.ChargingStation, [GridDirection.East, GridDirection.South]),
            new(2, 1, 2, GridCellType.Location, [GridDirection.West, GridDirection.South]),
            new(2, 2, 1, GridCellType.Aisle, [GridDirection.North, GridDirection.East]),
            new(2, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 2),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1, Layer: 1),
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 2, Column: 1, Layer: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = new GridSpec { Cells = cells },
        };

        var ex = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
        Assert.Contains("库位不可达", ex.Message);
        Assert.Contains("L2-", ex.Message);
    }

    [Fact]
    public void MultiLayerWithDisconnectedLayer1HoistFromConveyor_UpperLayerLocationsUnreachable_IsRejected()
    {
        var cells = new List<GridCellSpec>
        {
            // 第 1 层：左半区 (C1-C2) 含输送线与库位，右半区 (C3) 含提升机井道口但与左半区断开
            new(1, 1, 1, GridCellType.ChargingStation, [GridDirection.East, GridDirection.South]),
            new(1, 1, 2, GridCellType.Aisle, [GridDirection.West, GridDirection.South]),
            new(1, 1, 3, GridCellType.HoistAccess, [GridDirection.South]),
            new(1, 2, 1, GridCellType.Conveyor, [GridDirection.North, GridDirection.East]),
            new(1, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
            new(1, 2, 3, GridCellType.Aisle, [GridDirection.North]),

            // 第 2 层：整层联通（库位可到本层井道口，但无法从第 1 层输送线跨层到达）
            new(2, 1, 1, GridCellType.ChargingStation, [GridDirection.East, GridDirection.South]),
            new(2, 1, 2, GridCellType.Location, [GridDirection.West, GridDirection.East, GridDirection.South]),
            new(2, 1, 3, GridCellType.HoistAccess, [GridDirection.West, GridDirection.South]),
            new(2, 2, 1, GridCellType.Aisle, [GridDirection.North, GridDirection.East]),
            new(2, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West, GridDirection.East]),
            new(2, 2, 3, GridCellType.Aisle, [GridDirection.North, GridDirection.West]),
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 3, 2),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1, Layer: 1),
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 2, Column: 1, Layer: 1),
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 3, Layer: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = new GridSpec { Cells = cells },
        };

        var ex = Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
        Assert.Contains("库位不可达", ex.Message);
        Assert.Contains("L2-", ex.Message);
    }
}
