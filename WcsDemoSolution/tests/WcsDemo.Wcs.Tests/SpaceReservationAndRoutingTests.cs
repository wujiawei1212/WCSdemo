using WcsDemo.Contracts.Devices;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class SpaceReservationAndRoutingTests
{
    [Fact]
    public void TryAcquireMoveWindow_EnforcesWindowSizeOpposingBlockAndSameDirectionSpacing()
    {
        var time = new TestTimeProvider();
        var mgr = new SpaceReservationManager(time);

        var path1 = new[]
        {
            new GridCoord(1, 3, 1),
            new GridCoord(1, 3, 2),
            new GridCoord(1, 3, 3),
            new GridCoord(1, 3, 4),
        };
        var ok1 = mgr.TryAcquireMoveWindow("SHUTTLE-01", 1, path1, windowAhead: 2, out var conflict1);
        Assert.True(ok1);
        Assert.Null(conflict1);

        // 相向进入 SHUTTLE-01 已预约的 (1,3,2) / (1,3,3) 应被拒绝
        var opposingPath = new[]
        {
            new GridCoord(1, 3, 4),
            new GridCoord(1, 3, 3),
            new GridCoord(1, 3, 2),
        };
        var okOpp = mgr.TryAcquireMoveWindow("SHUTTLE-02", 2, opposingPath, windowAhead: 2, out var conflictOpp);
        Assert.False(okOpp);
        Assert.NotNull(conflictOpp);

        // 同向跟随但在 2 格窗口内重叠也应等待（不发生原子部分泄漏）
        var followPath = new[]
        {
            new GridCoord(1, 3, 1),
            new GridCoord(1, 3, 2),
        };
        var okFollow = mgr.TryAcquireMoveWindow("SHUTTLE-02", 2, followPath, windowAhead: 2, out var conflictFollow);
        Assert.False(okFollow);
        Assert.Equal("Cell(1,3,1)", conflictFollow);
        Assert.DoesNotContain(mgr.GetSnapshot(), e => e.DeviceId == "SHUTTLE-02");

        // SHUTTLE-01 向前推进一步后释放 (1,3,1)，并将当前物理格更新至 (1,3,2)
        mgr.AdvanceMoveWindow("SHUTTLE-01", new GridCoord(1, 3, 1), new GridCoord(1, 3, 2));
        Assert.DoesNotContain(mgr.GetSnapshot(), e => e.Resource.ToKeyString() == "Cell(1,3,1)");

        // 释放未用窗口仅保留当前物理格 (1,3,2)
        mgr.ReleaseUnusedWindow("SHUTTLE-01", new GridCoord(1, 3, 2));
        var remaining = Assert.Single(mgr.GetSnapshot(), e => e.DeviceId == "SHUTTLE-01");
        Assert.Equal("Cell(1,3,2)", remaining.Resource.ToKeyString());
        Assert.Equal(ReservationKind.Physical, remaining.Kind);
    }

    [Fact]
    public void TryAcquireHoistTransfer_IsAtomicWhenTargetAccessOccupied()
    {
        var time = new TestTimeProvider();
        var mgr = new SpaceReservationManager(time);

        // 先让 SHUTTLE-02 占用目标层井道口 (2,1,1)
        mgr.RegisterPhysicalCell("SHUTTLE-02", new GridCoord(2, 1, 1));

        var ok = mgr.TryAcquireHoistTransfer(
            "SHUTTLE-01",
            taskId: 10,
            hoistId: "LIFT-01",
            targetLayer: 2,
            targetAccessCoord: new GridCoord(2, 1, 1),
            out var conflict);

        Assert.False(ok);
        Assert.Equal("Cell(2,1,1)", conflict);
        // 确认未留下任何 SHUTTLE-01 的 HoistCabin/HoistAccess 半成品预约
        Assert.DoesNotContain(mgr.GetSnapshot(), e => e.DeviceId == "SHUTTLE-01");
    }

    [Fact]
    public void RoutePlanner_AvoidsLoadedLocationsAndPrefersConflictFreePath()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var planner = new RoutePlanner();

        var start = new GridCoord(1, 2, 1);
        var goal = new GridCoord(1, 2, 4);

        // R2-C02-L01 与 R2-C03-L01 有货时，载货车必须绕行（未占用充电桩时可走第 1 排或第 3 排；第 1 排充电桩被占用时必须绕行第 3 排过道）
        var cargoBlocked = new HashSet<GridCoord>
        {
            new(1, 2, 2),
            new(1, 2, 3),
        };
        var loadedPathFreeStation = planner.FindPath(
            topology, start, goal, isLoaded: true,
            cargoBlocked, new HashSet<GridCoord>());

        Assert.NotNull(loadedPathFreeStation);
        Assert.DoesNotContain(new GridCoord(1, 2, 2), loadedPathFreeStation);
        Assert.DoesNotContain(new GridCoord(1, 2, 3), loadedPathFreeStation);
        Assert.Equal(6, loadedPathFreeStation.Count);

        var occupiedStations = new HashSet<GridCoord> { new(1, 1, 3) };
        var loadedPath = planner.FindPath(
            topology, start, goal, isLoaded: true,
            cargoBlocked, occupiedStations);

        Assert.NotNull(loadedPath);
        Assert.DoesNotContain(new GridCoord(1, 2, 2), loadedPath);
        Assert.DoesNotContain(new GridCoord(1, 2, 3), loadedPath);
        Assert.DoesNotContain(new GridCoord(1, 1, 3), loadedPath);
        Assert.Contains(new GridCoord(1, 3, 2), loadedPath);

        // 空车不受有货库位限制，且优先避开其他车动态占用的格
        var emptyDirectPath = planner.FindPath(
            topology, start, goal, isLoaded: false,
            cargoBlocked, new HashSet<GridCoord>());
        Assert.NotNull(emptyDirectPath);
        Assert.Contains(new GridCoord(1, 2, 2), emptyDirectPath);

        var dynamicAvoid = new HashSet<GridCoord> { new(1, 2, 2), new(1, 2, 3) };
        var emptyPath = planner.FindPath(
            topology, start, goal, isLoaded: false,
            cargoBlocked, new HashSet<GridCoord>(), dynamicAvoid,
            preferConflictFree: true, allowFallbackOnDynamicBlock: false);

        Assert.NotNull(emptyPath);
        Assert.DoesNotContain(new GridCoord(1, 2, 2), emptyPath);
    }

    [Fact]
    public void HoistScheduler_PrefersIdleAndCloserHoist()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        store.ApplyStatusReport(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));

        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var scheduler = new HoistScheduler(planner, reservations, store);

        // 车在 (1,2,4)，离 LIFT-02 (1,1,4) 仅 1 步且 LIFT-02 当前在 1 层
        var selection = scheduler.SelectBestHoist(
            topology,
            shuttleId: "SHUTTLE-02",
            shuttleCoord: new GridCoord(1, 2, 4),
            sourceLayer: 1,
            targetLayer: 2,
            isLoaded: false,
            blockedCargoCells: new HashSet<GridCoord>());

        Assert.NotNull(selection);
        Assert.Equal("LIFT-02", selection.HoistId);
        Assert.Equal(new GridCoord(1, 1, 4), selection.SourceAccess);
        Assert.Equal(new GridCoord(2, 1, 4), selection.TargetAccess);
    }

    [Fact]
    public void TryAcquireHoistShaft_EnforcesHoistCabinMutualExclusion()
    {
        var time = new TestTimeProvider();
        var mgr = new SpaceReservationManager(time);

        mgr.ReserveHoistCabin("SHUTTLE-01", "LIFT-01", taskId: 42);
        // 他车不得覆盖已占用的轿厢预约
        mgr.ReserveHoistCabin("SHUTTLE-02", "LIFT-01", taskId: 77);
        Assert.True(mgr.IsHoistCabinFree("LIFT-01", "SHUTTLE-01"));
        Assert.False(mgr.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));

        // allowedShuttleInCabin 为 null（如 LiftMoveStage）或为他车时必须被拒绝
        var deniedNull = mgr.TryAcquireHoistShaft(
            "LIFT-01", taskId: 99, targetLayer: 2, allowedShuttleAtTargetAccess: null,
            out var conflictNull, allowedShuttleInCabin: null);
        Assert.False(deniedNull);
        Assert.Equal("HoistCabin(LIFT-01)", conflictNull);

        var deniedOther = mgr.TryAcquireHoistShaft(
            "LIFT-01", taskId: 99, targetLayer: 2, allowedShuttleAtTargetAccess: null,
            out var conflictOther, allowedShuttleInCabin: "SHUTTLE-02");
        Assert.False(deniedOther);
        Assert.Equal("HoistCabin(LIFT-01)", conflictOther);

        // 允许轿厢内同一台穿梭车调用提升机井道
        var allowedSame = mgr.TryAcquireHoistShaft(
            "LIFT-01", taskId: 42, targetLayer: 2, allowedShuttleAtTargetAccess: null,
            out var conflictSame, allowedShuttleInCabin: "SHUTTLE-01");
        Assert.True(allowedSame);
        Assert.Null(conflictSame);
    }

    [Fact]
    public void RoutePlanner_WhenAvoidGoalIfDynamicBlockedTrue_ReturnsNullIfGoalBlocked()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var planner = new RoutePlanner();

        var start = new GridCoord(1, 2, 1);
        var goal = new GridCoord(1, 2, 4);
        var dynamicAvoid = new HashSet<GridCoord> { goal };

        // 默认 avoidGoalIfDynamicBlocked = false 时仍允许以动态占用格作为终点
        var defaultPath = planner.FindPath(
            topology,
            start,
            goal,
            isLoaded: false,
            blockedCargoCells: new HashSet<GridCoord>(),
            occupiedChargingStations: new HashSet<GridCoord>(),
            dynamicAvoidCells: dynamicAvoid,
            preferConflictFree: true,
            allowFallbackOnDynamicBlock: false);
        Assert.NotNull(defaultPath);

        // 开启 avoidGoalIfDynamicBlocked = true 且禁止回退时，终点被动态占用应返回 null
        var blockedGoalPath = planner.FindPath(
            topology,
            start,
            goal,
            isLoaded: false,
            blockedCargoCells: new HashSet<GridCoord>(),
            occupiedChargingStations: new HashSet<GridCoord>(),
            dynamicAvoidCells: dynamicAvoid,
            preferConflictFree: true,
            allowFallbackOnDynamicBlock: false,
            avoidGoalIfDynamicBlocked: true);
        Assert.Null(blockedGoalPath);
    }
}
