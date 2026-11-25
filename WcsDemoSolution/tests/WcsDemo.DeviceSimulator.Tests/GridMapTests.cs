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
}
