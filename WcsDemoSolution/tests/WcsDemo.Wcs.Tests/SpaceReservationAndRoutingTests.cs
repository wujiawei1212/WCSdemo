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

    [Fact]
    public void RoutePlanner_ExcludesHoistAccessByDefault_InSameLayerPathfinding()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var planner = new RoutePlanner();

        // 在示例拓扑中 (1,1,1) 为 HoistAccess，(1,2,1) -> (1,1,2) 若途经 (1,1,1) 仅 2 步，
        // 但默认同层寻路必须排除 HoistAccess，绕行 (1,2,1)->(1,2,2)->(1,1,2)
        var path = planner.FindPath(
            topology,
            start: new GridCoord(1, 2, 1),
            goal: new GridCoord(1, 1, 2),
            isLoaded: false,
            blockedCargoCells: new HashSet<GridCoord>(),
            occupiedChargingStations: new HashSet<GridCoord>());

        Assert.NotNull(path);
        Assert.DoesNotContain(new GridCoord(1, 1, 1), path);
        Assert.Contains(new GridCoord(1, 2, 2), path);

        // 终点为 HoistAccess 时，默认同层寻路必须返回 null
        var toHoist = planner.FindPath(
            topology,
            start: new GridCoord(1, 2, 1),
            goal: new GridCoord(1, 1, 1),
            isLoaded: false,
            blockedCargoCells: new HashSet<GridCoord>(),
            occupiedChargingStations: new HashSet<GridCoord>());
        Assert.Null(toHoist);

        // 起点自身若已在 HoistAccess 上，允许迈出逃逸至非 HoistAccess 终点
        var escapePath = planner.FindPath(
            topology,
            start: new GridCoord(1, 1, 1),
            goal: new GridCoord(1, 2, 2),
            isLoaded: false,
            blockedCargoCells: new HashSet<GridCoord>(),
            occupiedChargingStations: new HashSet<GridCoord>());
        Assert.NotNull(escapePath);
        Assert.Equal(new GridCoord(1, 1, 1), escapePath[0]);
        Assert.Equal(new GridCoord(1, 2, 2), escapePath[^1]);
        Assert.DoesNotContain(new GridCoord(1, 1, 4), escapePath);
    }

    [Fact]
    public void HoistTaskPolicy_EnforcesEmptyMove_CarryShuttle_AndCarryCargoPreconditions()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        var reservations = new SpaceReservationManager(time);

        // 初始：LIFT-01 空闲无货、SHUTTLE-01 在远处 (1,3,2)
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2), IsLoaded: false));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85, IsLoaded: false, InHoist: false));

        // 1. EmptyMove：空闲、无车、无货 -> 允许（无论穿梭车是否在远处）
        Assert.True(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.EmptyMove, "LIFT-01", "SHUTTLE-01", store, reservations, out var reason1));
        Assert.Null(reason1);

        // 1a. 提升机 Busy -> 拒绝 EmptyMove
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Busy, new Position(1, 1, 2), IsLoaded: false));
        Assert.False(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.EmptyMove, "LIFT-01", "SHUTTLE-01", store, reservations, out _));

        // 1b. 提升机有货 -> 拒绝 EmptyMove
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2), IsLoaded: true));
        Assert.False(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.EmptyMove, "LIFT-01", "SHUTTLE-01", store, reservations, out _));

        // 2. CarryCargo（预留）：lift.IsLoaded == true 且无车且 Idle -> 允许
        Assert.True(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.CarryCargo, "LIFT-01", null, store, reservations, out var reasonCargo));
        Assert.Null(reasonCargo);

        // 2a. CarryCargo：箱内有车 -> 拒绝
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 2), 85, InHoist: true, HoistId: "LIFT-01"));
        Assert.False(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.CarryCargo, "LIFT-01", null, store, reservations, out _));

        // 2b. CarryCargo：无货 -> 拒绝
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85, InHoist: false));
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2), IsLoaded: false));
        Assert.False(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.CarryCargo, "LIFT-01", null, store, reservations, out _));

        // 3. CarryShuttle：穿梭车不在轿厢 -> 拒绝
        Assert.False(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.CarryShuttle, "LIFT-01", "SHUTTLE-01", store, reservations, out _));

        // 3a. 穿梭车在轿厢但 Busy -> 拒绝
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy, new Position(1, 1, 2), 85, InHoist: true, HoistId: "LIFT-01"));
        Assert.False(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.CarryShuttle, "LIFT-01", "SHUTTLE-01", store, reservations, out _));

        // 3b. 穿梭车在轿厢且 Idle、提升机 Idle -> 允许；同时 EmptyMove 应拒绝
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 2), 85, InHoist: true, HoistId: "LIFT-01"));
        Assert.True(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.CarryShuttle, "LIFT-01", "SHUTTLE-01", store, reservations, out var reasonShuttle));
        Assert.Null(reasonShuttle);
        Assert.False(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.EmptyMove, "LIFT-01", "SHUTTLE-01", store, reservations, out _));

        // 3c. CarryShuttle：提升机同时独立载货（lift.IsLoaded == true）-> 互斥拒绝
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2), IsLoaded: true));
        Assert.False(HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.CarryShuttle, "LIFT-01", "SHUTTLE-01", store, reservations, out var loadedReason));
        Assert.Equal("HoistLoaded(LIFT-01)", loadedReason);
    }

    [Fact]
    public void SpaceReservationManager_ReleaseHoistTargetExit_RetainsCabinAndReleasesTargetAccessAndExitWindow()
    {
        var time = new TestTimeProvider();
        var mgr = new SpaceReservationManager(time);
        var exitCoord = new GridCoord(2, 2, 1);

        Assert.True(mgr.TryAcquireHoistTransfer("SHUTTLE-01", 10, "LIFT-01", targetLayer: 2, exitCoord, out _));
        Assert.False(mgr.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));

        // 井道获取失败时释放目标层井道口与外侧出梯格未用窗口，但保留轿厢锁
        mgr.ReleaseHoistTargetExit("SHUTTLE-01", "LIFT-01", targetLayer: 2, exitCoord);

        Assert.False(mgr.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));
        Assert.True(mgr.IsHoistCabinFree("LIFT-01", "SHUTTLE-01"));
        // 其他穿梭车可正常使用该外侧出梯格与目标层井道口
        Assert.True(mgr.TryAcquireMoveWindow("SHUTTLE-02", 20, [new GridCoord(2, 2, 2), exitCoord], 2, out _));
        Assert.True(mgr.TryAcquireHoistShaft("LIFT-01", 20, targetLayer: 2, allowedShuttleAtTargetAccess: null, out _, allowedShuttleInCabin: "SHUTTLE-01"));
    }

    [Fact]
    public void TrySwitchHoistCabin_AtomicallyAcquiresNewAndReleasesOld_AndKeepsOldOnConflict()
    {
        var time = new TestTimeProvider();
        var mgr = new SpaceReservationManager(time);

        Assert.True(mgr.TryAcquireHoistCabin("SHUTTLE-01", 10, "LIFT-01", out _));
        Assert.True(mgr.TryAcquireHoistCabin("SHUTTLE-02", 20, "LIFT-02", out _));

        // LIFT-02 已被 SHUTTLE-02 占用时切换失败，且必须保留 SHUTTLE-01 对 LIFT-01 的原有占用
        var blocked = mgr.TrySwitchHoistCabin("SHUTTLE-01", 10, "LIFT-01", "LIFT-02", out var conflict);
        Assert.False(blocked);
        Assert.Equal("HoistCabin(LIFT-02)", conflict);
        Assert.True(mgr.IsHoistCabinFree("LIFT-01", "SHUTTLE-01"));
        Assert.False(mgr.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));

        // 释放 LIFT-02 后切换成功：原子占用 LIFT-02 并释放 LIFT-01
        mgr.ReleaseHoistCabin("SHUTTLE-02", "LIFT-02");
        var switched = mgr.TrySwitchHoistCabin("SHUTTLE-01", 10, "LIFT-01", "LIFT-02", out var switchConflict);
        Assert.True(switched);
        Assert.Null(switchConflict);
        Assert.True(mgr.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));
        Assert.True(mgr.IsHoistCabinFree("LIFT-02", "SHUTTLE-01"));
        Assert.False(mgr.IsHoistCabinFree("LIFT-02", "SHUTTLE-02"));
    }

    [Fact]
    public void IsHoistShaftFree_AndReleaseHoistShaft_EnforceTaskOwnership()
    {
        var time = new TestTimeProvider();
        var mgr = new SpaceReservationManager(time);

        Assert.True(mgr.IsHoistShaftFree("LIFT-01"));
        Assert.True(mgr.TryAcquireHoistShaft("LIFT-01", taskId: 101, targetLayer: 2, null, out _));
        Assert.False(mgr.IsHoistShaftFree("LIFT-01"));

        // 他任务尝试释放不会误清 task 101 的井道锁
        mgr.ReleaseHoistShaft("LIFT-01", expectedTaskId: 202);
        Assert.False(mgr.IsHoistShaftFree("LIFT-01"));

        // 归属任务释放后恢复空闲
        mgr.ReleaseHoistShaft("LIFT-01", expectedTaskId: 101);
        Assert.True(mgr.IsHoistShaftFree("LIFT-01"));
    }

    [Fact]
    public void HoistScheduler_RequireFreeAndIdle_SkipsOccupiedOrShaftLockedHoists()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        store.ApplyStatusReport(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 2)));

        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var scheduler = new HoistScheduler(planner, reservations, store);

        // LIFT-01 轿厢已被 SHUTTLE-02 占用，LIFT-02 空闲 -> 必须选 LIFT-02
        reservations.TryAcquireHoistCabin("SHUTTLE-02", 1, "LIFT-01", out _);
        var sel1 = scheduler.SelectBestHoist(
            topology, "SHUTTLE-01", new GridCoord(1, 2, 1), 1, 2,
            isLoaded: false, new HashSet<GridCoord>(),
            requireFreeAndIdle: true);
        Assert.NotNull(sel1);
        Assert.Equal("LIFT-02", sel1.HoistId);

        // LIFT-02 井道也被锁定时，两台都不可用 -> 返回 null
        reservations.TryAcquireHoistShaft("LIFT-02", 2, 1, null, out _);
        var sel2 = scheduler.SelectBestHoist(
            topology, "SHUTTLE-01", new GridCoord(1, 2, 1), 1, 2,
            isLoaded: false, new HashSet<GridCoord>(),
            requireFreeAndIdle: true);
        Assert.Null(sel2);
    }

    [Fact]
    public void HoistScheduler_RequireConflictFreeApproach_SkipsPhysicallyBlockedHoist()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        store.ApplyStatusReport(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));

        var reservations = new SpaceReservationManager(time);
        // 物理堵死 LIFT-01 的全部源层外侧等候格 (1,2,1) 与 (1,1,2)
        reservations.RegisterPhysicalCell("SHUTTLE-B1", new GridCoord(1, 2, 1));
        reservations.RegisterPhysicalCell("SHUTTLE-B2", new GridCoord(1, 1, 2));

        var planner = new RoutePlanner();
        var scheduler = new HoistScheduler(planner, reservations, store);

        var sel = scheduler.SelectBestHoist(
            topology, "SHUTTLE-01", new GridCoord(1, 2, 2), 1, 2,
            isLoaded: false, new HashSet<GridCoord>(),
            requireFreeAndIdle: true,
            requireConflictFreeApproach: true);

        Assert.NotNull(sel);
        Assert.Equal("LIFT-02", sel.HoistId);
    }
}
