using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class TopologyAndStateStoreTests
{
    public static WcsGridTopology CreateSampleTopology()
    {
        var warehouse = new Warehouse("测试立库", 3, 4, 2);
        var version = new LayoutVersion(1, 1, "{}");

        var cells = new List<GridCell>();
        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new GridCell(1, layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(1, layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 1, 4, GridCellKind.HoistAccess, GridDirection.South | GridDirection.West));

            cells.Add(new GridCell(1, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(1, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));

            cells.Add(new GridCell(1, layer, 3, 1, layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle, GridDirection.North | GridDirection.East));
            cells.Add(new GridCell(1, layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(1, layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(1, layer, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West));
        }

        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 80),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 4, 1, 80),
            new(1, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
            new(1, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            new(1, "LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1),
        };

        var stations = new List<ChargingStation>
        {
            new(1, "CHG-L01", 1, 1, 3),
            new(1, "CHG-L02", 2, 1, 3),
        };

        var buffers = new List<BufferPosition>
        {
            new(1, "BUF-R3C3-L01", 1, 3, 3, 1),
            new(1, "BUF-R3C3-L02", 2, 3, 3, 1),
        };

        return WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);
    }

    [Fact]
    public void Build_ResolvesLocationBufferStationAndHoistAccess()
    {
        var topology = CreateSampleTopology();

        Assert.True(topology.TryResolveCode("R2-C03-L02", out var locCoord));
        Assert.Equal(new GridCoord(2, 2, 3), locCoord);

        Assert.True(topology.TryResolveCode("BUF-R3C3-L01", out var bufCoord));
        Assert.Equal(new GridCoord(1, 3, 3), bufCoord);

        Assert.True(topology.TryResolveCode("CHG-L02", out var chgCoord));
        Assert.Equal(new GridCoord(2, 1, 3), chgCoord);

        Assert.Equal(new GridCoord(2, 1, 1), topology.GetHoistAccess("LIFT-01", 2));
        Assert.Equal(new GridCoord(1, 1, 4), topology.GetHoistAccess("LIFT-02", 1));
        Assert.True(topology.TryGetHoistIdAt(new GridCoord(1, 1, 4), out var hoistId));
        Assert.Equal("LIFT-02", hoistId);

        var standby = topology.FindStandbyCells(1);
        Assert.NotEmpty(standby);
        Assert.Equal(new GridCoord(1, 3, 3), standby[0]);
        Assert.DoesNotContain(new GridCoord(1, 1, 3), standby);
        Assert.DoesNotContain(new GridCoord(1, 1, 1), standby);
        Assert.DoesNotContain(new GridCoord(1, 1, 4), standby);
    }

    [Fact]
    public void GetAllChargingStationsAndCellsOnLayer_ReturnsOrderedCrossLayerSnapshot()
    {
        var topology = CreateSampleTopology();

        var allStations = topology.GetAllChargingStations();
        Assert.Equal(2, allStations.Count);
        Assert.Equal("CHG-L01", allStations[0].Code);
        Assert.Equal(1, allStations[0].Layer);
        Assert.Equal("CHG-L02", allStations[1].Code);
        Assert.Equal(2, allStations[1].Layer);

        var layer2Cells = topology.GetCellsOnLayer(2);
        Assert.Equal(12, layer2Cells.Count);
        Assert.All(layer2Cells, c => Assert.Equal(2, c.Layer));
        Assert.Empty(topology.GetCellsOnLayer(99));
    }

    [Fact]
    public void Build_SupportsMultipleChargingStationsConveyorsAndFromCoordStandby()
    {
        var warehouse = new Warehouse("多桩与输送线测试仓", 3, 5, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Buffer, GridDirection.East | GridDirection.South),
            new(1, 1, 1, 2, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 1, 3, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 1, 4, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 1, 5, GridCellKind.Buffer, GridDirection.South | GridDirection.West),

            new(1, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South),
            new(1, 1, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 2, 5, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West),

            new(1, 1, 3, 1, GridCellKind.Conveyor, GridDirection.North | GridDirection.East),
            new(1, 1, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West),
            new(1, 1, 3, 3, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West),
            new(1, 1, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West),
            new(1, 1, 3, 5, GridCellKind.Conveyor, GridDirection.North | GridDirection.West),
        };

        var devices = new List<DeviceInstance>
        {
            new(1, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
            new(1, "CONVEYOR-02", DeviceKind.Conveyor, 5202, 3, 5, 1),
        };
        var stations = new List<ChargingStation>
        {
            new(1, "CHG-L1-A", 1, 1, 2),
            new(1, "CHG-L1-B", 1, 1, 4),
        };
        var buffers = new List<BufferPosition>
        {
            new(1, "BUF-R1C1-L01", 1, 1, 1, 1),
            new(1, "BUF-R1C5-L01", 1, 1, 5, 1),
        };

        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);

        var layer1Stations = topology.GetChargingStations(1);
        Assert.Equal(2, layer1Stations.Count);
        Assert.Equal("CHG-L1-A", topology.TryGetChargingStationAt(new GridCoord(1, 1, 2))?.Code);
        Assert.Equal("CHG-L1-B", topology.TryGetChargingStationAt(new GridCoord(1, 1, 4))?.Code);
        Assert.Null(topology.TryGetChargingStationAt(new GridCoord(1, 1, 3)));
        Assert.True(topology.IsChargingStation(new GridCoord(1, 1, 2)));
        Assert.True(topology.IsChargingStation(new GridCoord(1, 1, 4)));
        Assert.False(topology.IsChargingStation(new GridCoord(1, 1, 3)));

        Assert.True(topology.TryGetConveyorCoord("conveyor-01", out var conv1Coord));
        Assert.Equal(new GridCoord(1, 3, 1), conv1Coord);
        Assert.True(topology.TryResolveCode("conveyor-02", out var conv2Coord));
        Assert.Equal(new GridCoord(1, 3, 5), conv2Coord);
        Assert.Equal("CONVEYOR-01", topology.TryGetConveyorAt(new GridCoord(1, 3, 1))?.DeviceId);
        Assert.Null(topology.TryGetConveyorAt(new GridCoord(1, 1, 1)));

        var standbyNearB = topology.FindStandbyCells(1, new GridCoord(1, 1, 4));
        Assert.Equal(new GridCoord(1, 1, 5), standbyNearB[0]);
        Assert.Equal(new GridCoord(1, 1, 1), standbyNearB[1]);
        Assert.DoesNotContain(new GridCoord(1, 3, 1), standbyNearB);
        Assert.DoesNotContain(new GridCoord(1, 3, 5), standbyNearB);
    }

    [Fact]
    public void DeviceStateStore_TracksReportsAndDrainsDirtySnapshots()
    {
        var topology = CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);

        store.ResetForLayout(topology);
        Assert.Equal(5, store.ListAll().Count);
        Assert.False(store.AreAllConnectedDevicesReported());

        store.MarkConnected("SHUTTLE-01");
        Assert.False(store.AreAllConnectedDevicesReported());

        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01",
            DeviceType.Shuttle,
            DeviceState.Charging,
            new Position(1, 3, 1),
            BatteryLevel: 45.5,
            ChargingState: ChargingState.Charging,
            IsLoaded: true,
            InHoist: false,
            HoistId: null));

        Assert.True(store.AreAllConnectedDevicesReported());
        var state = store.TryGet("SHUTTLE-01");
        Assert.NotNull(state);
        Assert.Equal(DeviceRunState.Charging, state.State);
        Assert.Equal(DeviceChargingState.Charging, state.ChargingState);
        Assert.Equal(45.5, state.BatteryLevel);
        Assert.Equal(new GridCoord(1, 1, 3), state.Position);
        Assert.True(state.IsLoaded);

        var dirty = store.DrainDirtySnapshots();
        Assert.Single(dirty);
        Assert.Equal("SHUTTLE-01", dirty[0].DeviceId);
        Assert.Empty(store.DrainDirtySnapshots());

        store.MarkDisconnected("SHUTTLE-01");
        Assert.Equal(DeviceRunState.Offline, store.TryGet("SHUTTLE-01")!.State);
        Assert.Single(store.DrainDirtySnapshots());
    }

    [Fact]
    public void DeviceStateStore_NeverReportedDevice_DoesNotMarkDirtyOnDisconnectOrAppearInEverReportedSnapshots()
    {
        var topology = CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);

        store.ResetForLayout(topology);

        // SHUTTLE-02 从未上报过状态，建连后立刻断线不得置脏，也不得出现在停机全量刷库集合中
        store.MarkConnected("SHUTTLE-02");
        var disconnected = store.MarkDisconnected("SHUTTLE-02");
        Assert.NotNull(disconnected);
        Assert.Equal(DeviceRunState.Offline, disconnected.State);
        Assert.Empty(store.DrainDirtySnapshots());
        Assert.Empty(store.TakeEverReportedSnapshots());

        // SHUTTLE-01 实报载货后应进入停机全量刷库集合，且其后续断线仍会标脏并保留最后实报的载货态
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01",
            DeviceType.Shuttle,
            DeviceState.Idle,
            new Position(2, 1, 1),
            BatteryLevel: 85,
            ChargingState: ChargingState.NotCharging,
            IsLoaded: true,
            InHoist: false,
            HoistId: null));

        var everReported = store.TakeEverReportedSnapshots();
        var single = Assert.Single(everReported);
        Assert.Equal("SHUTTLE-01", single.DeviceId);
        Assert.True(single.IsLoaded);
        Assert.Empty(store.DrainDirtySnapshots());

        store.MarkDisconnected("SHUTTLE-01");
        var dirtyAfterDisconnect = Assert.Single(store.DrainDirtySnapshots());
        Assert.Equal("SHUTTLE-01", dirtyAfterDisconnect.DeviceId);
        Assert.Equal(DeviceRunState.Offline, dirtyAfterDisconnect.State);
        Assert.True(dirtyAfterDisconnect.IsLoaded);
        Assert.Single(store.TakeEverReportedSnapshots(), s => s.DeviceId == "SHUTTLE-01");
    }
}
