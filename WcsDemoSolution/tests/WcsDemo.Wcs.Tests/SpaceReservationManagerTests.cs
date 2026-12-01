using WcsDemo.Domain.Layout;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class SpaceReservationManagerTests
{
    [Fact]
    public void ReservationResourceKey_FormatsChargingStationAndConveyorPortKeys()
    {
        var stationKey = ReservationResourceKey.ChargingStation(new GridCoord(1, 2, 5));
        Assert.Equal(ReservationResourceType.ChargingStation, stationKey.Type);
        Assert.Equal("ChargingStation(1,2,5)", stationKey.ToKeyString());

        var conveyorKey = ReservationResourceKey.ConveyorPort("conveyor-01");
        Assert.Equal(ReservationResourceType.ConveyorPort, conveyorKey.Type);
        Assert.Equal("ConveyorPort(CONVEYOR-01)", conveyorKey.ToKeyString());
    }

    [Fact]
    public void TryAcquireChargingStation_SameLayerDifferentCoords_IsolatesStationsAndReleasesPrecisely()
    {
        var time = new TestTimeProvider();
        var mgr = new SpaceReservationManager(time);
        var stationA = new GridCoord(1, 1, 2);
        var stationB = new GridCoord(1, 1, 5);

        Assert.True(mgr.TryAcquireChargingStation("SHUTTLE-01", 101, stationA, out var conflictA));
        Assert.Null(conflictA);

        // 同层另一充电桩应允许并发预约
        Assert.True(mgr.TryAcquireChargingStation("SHUTTLE-02", 102, stationB, out var conflictB));
        Assert.Null(conflictB);

        // 抢占已被 SHUTTLE-01 占用的精确桩位应失败并返回精确键
        Assert.False(mgr.TryAcquireChargingStation("SHUTTLE-03", 103, stationA, out var conflictC));
        Assert.Equal("ChargingStation(1,1,2)", conflictC);

        Assert.False(mgr.IsChargingStationOccupiedByOther(stationA, "SHUTTLE-01"));
        Assert.True(mgr.IsChargingStationOccupiedByOther(stationA, "SHUTTLE-02"));
        Assert.True(mgr.IsChargingStationOccupiedByOther(stationB, "SHUTTLE-01"));

        // 精确释放 stationA 不影响同层 stationB
        mgr.ReleaseChargingStation("SHUTTLE-01", stationA);
        Assert.False(mgr.IsChargingStationOccupiedByOther(stationA, "SHUTTLE-03"));
        Assert.True(mgr.IsChargingStationOccupiedByOther(stationB, "SHUTTLE-03"));

        // 按设备释放全部充电桩预约
        mgr.ReleaseChargingStationsForDevice("SHUTTLE-02");
        Assert.False(mgr.IsChargingStationOccupiedByOther(stationB, "SHUTTLE-03"));
    }

    [Fact]
    public void TryAcquireConveyorPort_SupportsSameTaskReentryBlocksOtherTaskAndChecksExpectedTaskOnRelease()
    {
        var time = new TestTimeProvider();
        var mgr = new SpaceReservationManager(time);

        Assert.True(mgr.TryAcquireConveyorPort("conveyor-01", "CONVEYOR-01", taskId: 100, out var conflict1));
        Assert.Null(conflict1);

        // 同一任务可重入（含大小写归一化与切换当前持有设备）
        Assert.True(mgr.TryAcquireConveyorPort("CONVEYOR-01", "SHUTTLE-01", taskId: 100, out var conflict2));
        Assert.Null(conflict2);

        // 不同任务不可抢占
        Assert.False(mgr.TryAcquireConveyorPort("CONVEYOR-01", "SHUTTLE-02", taskId: 200, out var conflict3));
        Assert.Equal("ConveyorPort(CONVEYOR-01)", conflict3);

        Assert.True(mgr.IsConveyorPortOccupied("conveyor-01"));
        Assert.False(mgr.IsConveyorPortOccupied("conveyor-01", excludeTaskId: 100));
        Assert.True(mgr.IsConveyorPortOccupied("conveyor-01", excludeTaskId: 200));

        // 期望任务号不匹配时不释放
        mgr.ReleaseConveyorPort("conveyor-01", expectedTaskId: 200);
        Assert.True(mgr.IsConveyorPortOccupied("conveyor-01"));

        // 期望任务号匹配时释放
        mgr.ReleaseConveyorPort("conveyor-01", expectedTaskId: 100);
        Assert.False(mgr.IsConveyorPortOccupied("conveyor-01"));

        // 不指定 expectedTaskId 时无条件释放
        Assert.True(mgr.TryAcquireConveyorPort("CONVEYOR-01", "CONVEYOR-01", taskId: 200, out _));
        mgr.ReleaseConveyorPort("conveyor-01");
        Assert.False(mgr.IsConveyorPortOccupied("CONVEYOR-01"));
    }

    [Fact]
    public void GetOccupiedConveyorCoords_ResolvesCoordsFromTopologyAndExcludesOwnTask()
    {
        var warehouse = new Warehouse("测试立库", 3, 4, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Conveyor, GridDirection.East | GridDirection.South),
            new(1, 1, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.West),
            new(1, 1, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.West),
            new(1, 1, 1, 4, GridCellKind.Conveyor, GridDirection.South | GridDirection.West),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 1, 1, 1),
            new(1, "CONVEYOR-02", DeviceKind.Conveyor, 5202, 1, 4, 1),
        };
        var stations = new List<ChargingStation>
        {
            new(1, "CHG-L1-R1-C3", 1, 1, 3),
        };
        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, stations, []);

        var mgr = new SpaceReservationManager(new TestTimeProvider());
        Assert.True(mgr.TryAcquireConveyorPort("CONVEYOR-01", "CONVEYOR-01", taskId: 10, out _));
        Assert.True(mgr.TryAcquireConveyorPort("CONVEYOR-02", "CONVEYOR-02", taskId: 20, out _));

        var allOccupied = mgr.GetOccupiedConveyorCoords(topology);
        Assert.Equal(2, allOccupied.Count);
        Assert.Contains(new GridCoord(1, 1, 1), allOccupied);
        Assert.Contains(new GridCoord(1, 1, 4), allOccupied);

        var othersForTask10 = mgr.GetOccupiedConveyorCoords(topology, excludeTaskId: 10);
        var onlyOther = Assert.Single(othersForTask10);
        Assert.Equal(new GridCoord(1, 1, 4), onlyOther);
    }

    [Fact]
    public void ReleaseAllForDevice_DoesNotReleaseConveyorPortLock()
    {
        var mgr = new SpaceReservationManager(new TestTimeProvider());
        Assert.True(mgr.TryAcquireConveyorPort("CONVEYOR-01", "CONVEYOR-01", taskId: 42, out _));
        mgr.RegisterPhysicalCell("CONVEYOR-01", new GridCoord(1, 3, 1));

        // 瞬断触发 ReleaseAllForDevice 时仅释放非 ConveyorPort 资源，保留输送线口独占锁
        mgr.ReleaseAllForDevice("CONVEYOR-01");
        Assert.True(mgr.IsConveyorPortOccupied("CONVEYOR-01"));
        Assert.Single(mgr.GetSnapshot(), e => e.Resource.Type == ReservationResourceType.ConveyorPort && e.TaskId == 42);
        Assert.DoesNotContain(mgr.GetSnapshot(), e => e.Resource.Type == ReservationResourceType.Cell);

        // 显式释放或 ClearAll 才解除 ConveyorPort 锁
        mgr.ReleaseConveyorPort("CONVEYOR-01", expectedTaskId: 42);
        Assert.False(mgr.IsConveyorPortOccupied("CONVEYOR-01"));

        Assert.True(mgr.TryAcquireConveyorPort("CONVEYOR-01", "CONVEYOR-01", taskId: 43, out _));
        mgr.ClearAll();
        Assert.False(mgr.IsConveyorPortOccupied("CONVEYOR-01"));
    }
}
