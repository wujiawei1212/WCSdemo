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

    [Fact]
    public void RegisterPhysicalCell_RemovesPreviousPhysicalCellForSameDevice()
    {
        var mgr = new SpaceReservationManager(new TestTimeProvider());
        var first = new GridCoord(1, 2, 1);
        var second = new GridCoord(1, 3, 2);

        mgr.RegisterPhysicalCell("SHUTTLE-01", first);
        mgr.RegisterPhysicalCell("SHUTTLE-01", second);

        var snapshot = mgr.GetSnapshot();
        Assert.DoesNotContain(snapshot, e => e.Resource == ReservationResourceKey.Cell(first));
        var only = Assert.Single(snapshot, e => e.DeviceId == "SHUTTLE-01");
        Assert.Equal(ReservationResourceKey.Cell(second), only.Resource);
        Assert.Equal(ReservationKind.Physical, only.Kind);
    }

    [Fact]
    public void RegisterPhysicalCell_PreservesDirectionAndTaskIdWhenAlreadyOwned()
    {
        var mgr = new SpaceReservationManager(new TestTimeProvider());
        var path = new[]
        {
            new GridCoord(1, 2, 1),
            new GridCoord(1, 2, 2),
        };
        Assert.True(mgr.TryAcquireMoveWindow("SHUTTLE-01", taskId: 10, path, windowAhead: 1, out _));

        // 周期 StatusReport 心跳再次登记同一格，不应冲掉 Direction 与 TaskId
        mgr.RegisterPhysicalCell("SHUTTLE-01", new GridCoord(1, 2, 1));

        var entry = Assert.Single(
            mgr.GetSnapshot(),
            e => e.Resource == ReservationResourceKey.Cell(new GridCoord(1, 2, 1)));
        Assert.Equal(ReservationKind.Physical, entry.Kind);
        Assert.Equal(StepDirection.East, entry.Direction);
        Assert.Equal(10, entry.TaskId);
    }

    [Fact]
    public void GetPhysicalCellsByOthers_ExcludesTransientWindowCells()
    {
        var mgr = new SpaceReservationManager(new TestTimeProvider());
        var path = new[]
        {
            new GridCoord(1, 2, 2),
            new GridCoord(1, 2, 3),
        };
        Assert.True(mgr.TryAcquireMoveWindow("SHUTTLE-02", taskId: 20, path, windowAhead: 1, out _));

        var allOthers = mgr.GetOccupiedCellsByOthers("SHUTTLE-01");
        Assert.Equal(2, allOthers.Count);
        Assert.Contains(new GridCoord(1, 2, 2), allOthers);
        Assert.Contains(new GridCoord(1, 2, 3), allOthers);

        var physicalOthers = mgr.GetPhysicalCellsByOthers("SHUTTLE-01");
        var onlyPhysical = Assert.Single(physicalOthers);
        Assert.Equal(new GridCoord(1, 2, 2), onlyPhysical);
    }

    [Fact]
    public void ReleaseChargingStationsExcept_ReleasesOldAdjacentStation()
    {
        var mgr = new SpaceReservationManager(new TestTimeProvider());
        var chg1 = new GridCoord(1, 1, 3);
        var chg2 = new GridCoord(1, 1, 4);

        Assert.True(mgr.TryAcquireChargingStation("SHUTTLE-01", taskId: 30, chg1, out _));
        Assert.True(mgr.TryAcquireChargingStation("SHUTTLE-01", taskId: 31, chg2, out _));

        mgr.ReleaseChargingStationsExcept("SHUTTLE-01", chg2);

        Assert.False(mgr.IsChargingStationOccupiedByOther(chg1, "SHUTTLE-02"));
        Assert.True(mgr.IsChargingStationOccupiedByOther(chg2, "SHUTTLE-02"));
    }

    [Fact]
    public void ReleaseHoistAll_ClearsShaftCabinAndAllLayerAccesses()
    {
        var mgr = new SpaceReservationManager(new TestTimeProvider());

        // LIFT-01 同时存在 HoistCabin、HoistAccess(L1/L2) 与 HoistShaft
        Assert.True(mgr.TryAcquireHoistTransfer("SHUTTLE-01", taskId: 1, "LIFT-01", targetLayer: 1, new GridCoord(1, 1, 1), out _));
        Assert.True(mgr.TryAcquireHoistTransfer("SHUTTLE-01", taskId: 1, "LIFT-01", targetLayer: 2, new GridCoord(2, 1, 1), out _));
        Assert.True(mgr.TryAcquireHoistShaft("LIFT-01", taskId: 1, targetLayer: 2, allowedShuttleAtTargetAccess: "SHUTTLE-01", out _, allowedShuttleInCabin: "SHUTTLE-01"));

        // LIFT-02 同样持有资源，不应被误清
        Assert.True(mgr.TryAcquireHoistTransfer("SHUTTLE-02", taskId: 2, "LIFT-02", targetLayer: 2, new GridCoord(2, 1, 4), out _));
        Assert.True(mgr.TryAcquireHoistShaft("LIFT-02", taskId: 2, targetLayer: 2, allowedShuttleAtTargetAccess: "SHUTTLE-02", out _, allowedShuttleInCabin: "SHUTTLE-02"));

        mgr.ReleaseHoistAll("LIFT-01");

        var snapshot = mgr.GetSnapshot();
        Assert.DoesNotContain(snapshot, e =>
            (e.Resource.Type is ReservationResourceType.HoistShaft
                or ReservationResourceType.HoistCabin
                or ReservationResourceType.HoistAccess)
            && string.Equals(e.Resource.HoistId, "LIFT-01", StringComparison.OrdinalIgnoreCase));

        Assert.Contains(snapshot, e => e.Resource == ReservationResourceKey.HoistShaft("LIFT-02"));
        Assert.Contains(snapshot, e => e.Resource == ReservationResourceKey.HoistCabin("LIFT-02"));
        Assert.Contains(snapshot, e => e.Resource == ReservationResourceKey.HoistAccess("LIFT-02", 2));
    }

    [Fact]
    public void AdvanceMoveWindow_WhenClearDirectionTrue_ResetsDirectionToNone()
    {
        var mgr = new SpaceReservationManager(new TestTimeProvider());
        var path = new[]
        {
            new GridCoord(1, 2, 1),
            new GridCoord(1, 2, 2),
        };
        Assert.True(mgr.TryAcquireMoveWindow("SHUTTLE-01", taskId: 50, path, windowAhead: 1, out _));

        mgr.AdvanceMoveWindow("SHUTTLE-01", new GridCoord(1, 2, 1), new GridCoord(1, 2, 2), clearDirection: true);

        var entry = Assert.Single(
            mgr.GetSnapshot(),
            e => e.Resource == ReservationResourceKey.Cell(new GridCoord(1, 2, 2)));
        Assert.Equal(ReservationKind.Physical, entry.Kind);
        Assert.Equal(StepDirection.None, entry.Direction);
    }

    [Fact]
    public void TryGetCellHolder_ReturnsHolderForPhysicalAndWindowAndFalseAfterRelease()
    {
        var mgr = new SpaceReservationManager(new TestTimeProvider());
        var start = new GridCoord(1, 2, 1);
        var next = new GridCoord(1, 3, 1);

        Assert.False(mgr.TryGetCellHolder(next, out var noneHolder));
        Assert.Null(noneHolder);

        Assert.True(mgr.TryAcquireMoveWindow("SHUTTLE-01", 10, [start, next], windowAhead: 2, out _));

        Assert.True(mgr.TryGetCellHolder(start, out var physicalHolder));
        Assert.Equal("SHUTTLE-01", physicalHolder);

        Assert.True(mgr.TryGetCellHolder(next, out var windowHolder));
        Assert.Equal("SHUTTLE-01", windowHolder);

        mgr.ReleaseUnusedWindow("SHUTTLE-01", start);
        Assert.False(mgr.TryGetCellHolder(next, out var releasedHolder));
        Assert.Null(releasedHolder);
    }

    [Fact]
    public void HasWindowReservation_DistinguishesPhysicalOnlyFromActiveMoveWindow()
    {
        var mgr = new SpaceReservationManager(new TestTimeProvider());
        var start = new GridCoord(1, 2, 1);
        var next = new GridCoord(1, 2, 2);

        // 未登记任何预约时返回 false
        Assert.False(mgr.HasWindowReservation("SHUTTLE-01"));
        Assert.False(mgr.HasWindowReservation(""));

        // 仅持有 Physical 物理占位时返回 false
        mgr.RegisterPhysicalCell("SHUTTLE-01", start);
        Assert.False(mgr.HasWindowReservation("SHUTTLE-01"));

        // 申请移动前瞻窗口（持有 Window 格）后返回 true（忽略大小写）
        Assert.True(mgr.TryAcquireMoveWindow("SHUTTLE-01", taskId: 60, [start, next], windowAhead: 1, out _));
        Assert.True(mgr.HasWindowReservation("SHUTTLE-01"));
        Assert.True(mgr.HasWindowReservation("shuttle-01"));
        Assert.False(mgr.HasWindowReservation("SHUTTLE-02"));

        // 释放未用窗口后恢复 false（Physical 仍保留）
        mgr.ReleaseUnusedWindow("SHUTTLE-01", start);
        Assert.False(mgr.HasWindowReservation("SHUTTLE-01"));
        Assert.True(mgr.TryGetCellHolder(start, out var holder));
        Assert.Equal("SHUTTLE-01", holder);
    }
}
