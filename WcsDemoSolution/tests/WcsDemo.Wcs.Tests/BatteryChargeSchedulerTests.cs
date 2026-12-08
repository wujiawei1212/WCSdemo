using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class BatteryChargeSchedulerTests
{
    private static (
        WcsGridTopology Topology,
        DeviceStateStore Store,
        SpaceReservationManager Reservations,
        BatteryChargeScheduler Scheduler) CreateMultiChargerContext()
    {
        // 1 层 3 排 5 列：
        // Row 1: (1,1) Buffer, (1,2) CHG-L1-A, (1,3) Aisle, (1,4) CHG-L1-B, (1,5) Buffer
        // Row 2: Location x 5
        // Row 3: Aisle x 5
        var warehouse = new Warehouse("双桩测试仓", 3, 5, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Buffer, GridDirection.East | GridDirection.South),
            new(1, 1, 1, 2, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 1, 3, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 1, 4, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 1, 5, GridCellKind.Buffer, GridDirection.South | GridDirection.West),
        };
        for (var col = 1; col <= 5; col++)
        {
            var conn2 = GridDirection.North | GridDirection.South;
            if (col > 1) conn2 |= GridDirection.West;
            if (col < 5) conn2 |= GridDirection.East;
            cells.Add(new GridCell(1, 1, 2, col, GridCellKind.Location, conn2));

            var conn3 = GridDirection.North;
            if (col > 1) conn3 |= GridDirection.West;
            if (col < 5) conn3 |= GridDirection.East;
            cells.Add(new GridCell(1, 1, 3, col, GridCellKind.Aisle, conn3));
        }

        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 80),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 5, 1, 80),
            new(1, "SHUTTLE-03", DeviceKind.Shuttle, 5103, 3, 3, 1, 80),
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
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var hoistScheduler = new HoistScheduler(planner, reservations, store);
        var scheduler = new BatteryChargeScheduler(store, reservations, planner, hoistScheduler);
        return (topology, store, reservations, scheduler);
    }

    [Fact]
    public void EvaluateShuttles_TwoLowBatteryShuttlesSameLayer_DispatchesEachToNearestDistinctCharger()
    {
        var (topology, store, _, scheduler) = CreateMultiChargerContext();
        var policy = new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90);
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();

        // SHUTTLE-01 靠近 CHG-L1-A (1,1,2)，SHUTTLE-02 靠近 CHG-L1-B (1,1,4)
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 5, 1), 14));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 3, 1), 85));

        var actions = scheduler.EvaluateShuttles(
            topology,
            policy,
            perDevice,
            busyShuttleIds: new HashSet<string>(),
            activeChargeShuttleIds: new HashSet<string>());

        Assert.Equal(2, actions.Count);
        Assert.Contains(actions, a => a is CreateChargeTaskAction { DeviceId: "SHUTTLE-01", TargetStationCode: "CHG-L1-A" });
        Assert.Contains(actions, a => a is CreateChargeTaskAction { DeviceId: "SHUTTLE-02", TargetStationCode: "CHG-L1-B" });
    }

    [Fact]
    public void EvaluateShuttles_TwoLowBatteryShuttlesNearSameCharger_AvoidsCollisionInSameTick()
    {
        var (topology, store, _, scheduler) = CreateMultiChargerContext();
        var policy = new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90);
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();

        // 两车均靠近 CHG-L1-A，同轮不应撞桩
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 15));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 3, 1), 85));

        var actions = scheduler.EvaluateShuttles(
            topology,
            policy,
            perDevice,
            busyShuttleIds: new HashSet<string>(),
            activeChargeShuttleIds: new HashSet<string>());

        Assert.Equal(2, actions.Count);
        Assert.Contains(actions, a => a is CreateChargeTaskAction { DeviceId: "SHUTTLE-01", TargetStationCode: "CHG-L1-A" });
        Assert.Contains(actions, a => a is CreateChargeTaskAction { DeviceId: "SHUTTLE-02", TargetStationCode: "CHG-L1-B" });
    }

    [Fact]
    public void EvaluateShuttles_NearestChargerOccupiedOrReserved_SelectsOtherFreeChargerAndBreaksTieByCode()
    {
        var (topology, store, reservations, scheduler) = CreateMultiChargerContext();
        var policy = new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90);
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();

        // 等距 (1,2,3) 到 CHG-L1-A 与 CHG-L1-B 均为 2 步，按 Code 字典序应选 CHG-L1-A
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 15));
        var tieActions = scheduler.EvaluateShuttles(
            topology, policy, perDevice, new HashSet<string>(), new HashSet<string>());
        var tieCharge = Assert.IsType<CreateChargeTaskAction>(Assert.Single(tieActions));
        Assert.Equal("CHG-L1-A", tieCharge.TargetStationCode);

        // CHG-L1-A 被他车物理占用时，靠近 A 的车应改选 CHG-L1-B
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-03", null, new GridCoord(1, 1, 2), out _));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 15));

        var fallbackActions = scheduler.EvaluateShuttles(
            topology, policy, perDevice, new HashSet<string>(), new HashSet<string>());
        var fallbackCharge = Assert.IsType<CreateChargeTaskAction>(Assert.Single(fallbackActions));
        Assert.Equal("CHG-L1-B", fallbackCharge.TargetStationCode);

        // 若 CHG-L1-B 也已被排队/执行中的充电任务预约，则无可用桩不生成动作
        var reservedTargets = new HashSet<GridCoord> { new(1, 1, 4) };
        var noneActions = scheduler.EvaluateShuttles(
            topology, policy, perDevice, new HashSet<string>(), new HashSet<string>(), reservedTargets);
        Assert.Empty(noneActions);
    }

    [Fact]
    public void EvaluateShuttles_FullyChargedOnSecondCharger_SelectsStandbyNearestToCurrentChargerCoord()
    {
        var (topology, store, _, scheduler) = CreateMultiChargerContext();
        var policy = new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90);
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();

        // SHUTTLE-02 停在第二个桩 CHG-L1-B (1,1,4) 且已充满，应选择距离 (1,1,4) 最近的缓冲格 (1,1,5) 而非 (1,1,1)
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 4, 1), 95, ChargingState.FullyCharged));

        var actions = scheduler.EvaluateShuttles(
            topology, policy, perDevice, new HashSet<string>(), new HashSet<string>());

        var leave = Assert.IsType<CreateLeaveChargerTaskAction>(Assert.Single(actions));
        Assert.Equal("SHUTTLE-02", leave.DeviceId);
        Assert.Equal("CHG-L1-B", leave.SourceStationCode);
        Assert.Equal("R1-C05-L01", leave.TargetStandbyCode);
    }

    private static (
        WcsGridTopology Topology,
        DeviceStateStore Store,
        SpaceReservationManager Reservations,
        BatteryChargeScheduler Scheduler) CreateThreeLayerContext(bool includeLift = true)
    {
        // 3 层 3 排 4 列，每层 1 个充电桩 (row=1, col=3)，1 台提升机 LIFT-01 (row=1, col=1)
        var warehouse = new Warehouse("三层跨层充电仓", 3, 4, 3);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>();
        var stations = new List<ChargingStation>();
        var buffers = new List<BufferPosition>();

        for (var layer = 1; layer <= 3; layer++)
        {
            cells.Add(new GridCell(1, layer, 1, 1,
                includeLift ? GridCellKind.HoistAccess : GridCellKind.Aisle,
                GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(1, layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 1, 4, GridCellKind.Aisle, GridDirection.South | GridDirection.West));

            cells.Add(new GridCell(1, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(1, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));

            cells.Add(new GridCell(1, layer, 3, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.East));
            cells.Add(new GridCell(1, layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(1, layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(1, layer, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West));

            stations.Add(new ChargingStation(1, $"CHG-L0{layer}", layer, 1, 3));
            buffers.Add(new BufferPosition(1, $"BUF-L0{layer}", layer, 3, 3, 1));
        }

        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 80),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 2, 1, 80),
            new(1, "SHUTTLE-03", DeviceKind.Shuttle, 5103, 1, 3, 1, 80),
        };
        if (includeLift)
            devices.Add(new DeviceInstance(1, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1));

        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        if (includeLift)
            store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));

        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var hoistScheduler = new HoistScheduler(planner, reservations, store);
        var scheduler = new BatteryChargeScheduler(store, reservations, planner, hoistScheduler);
        return (topology, store, reservations, scheduler);
    }

    [Fact]
    public void EvaluateShuttles_CurrentLayerChargersOccupied_SelectsNearestOtherLayerFreeCharger()
    {
        var (topology, store, reservations, scheduler) = CreateThreeLayerContext();
        var policy = new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90);
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();

        // 1 层充电桩被 SHUTTLE-03 占用，SHUTTLE-01 与 SHUTTLE-02 均在 1 层低电量 -> 分别选 2 层与 3 层空闲桩，且按层差优先选 2 层
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-03", null, new GridCoord(1, 1, 3), out _));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Charging, new Position(1, 3, 1), 40, ChargingState.Charging));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 15));

        var actions = scheduler.EvaluateShuttles(
            topology, policy, perDevice, new HashSet<string>(), new HashSet<string>());

        Assert.Equal(2, actions.Count);
        Assert.Contains(actions, a => a is CreateChargeTaskAction { DeviceId: "SHUTTLE-01", TargetStationCode: "CHG-L02" });
        Assert.Contains(actions, a => a is CreateChargeTaskAction { DeviceId: "SHUTTLE-02", TargetStationCode: "CHG-L03" });
    }

    [Fact]
    public void EvaluateShuttles_CrossLayerChargerUnreachableWithoutHealthyLift_DoesNotCreateChargeTask()
    {
        var (topology, store, reservations, scheduler) = CreateThreeLayerContext(includeLift: true);
        var policy = new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90);
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();

        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-03", null, new GridCoord(1, 1, 3), out _));
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Fault, new Position(1, 1, 1)));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));

        var actions = scheduler.EvaluateShuttles(
            topology, policy, perDevice, new HashSet<string>(), new HashSet<string>());

        Assert.Empty(actions);
    }

    [Fact]
    public void EvaluateShuttles_ChargerPhysicallyOccupiedByOtherShuttle_SkipsToNextAvailableCharger()
    {
        var (topology, store, reservations, scheduler) = CreateThreeLayerContext();
        var policy = new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90);
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();

        // 1 层桩虽无 ChargingStation 锁，但 SHUTTLE-03 物理停在 (1,1,3) 上 -> 应跳过 1 层桩改选 2 层空闲桩
        reservations.RegisterPhysicalCell("SHUTTLE-03", new GridCoord(1, 1, 3));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 3, 1), 85));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));

        var actions = scheduler.EvaluateShuttles(
            topology, policy, perDevice, new HashSet<string>(), new HashSet<string>());

        var charge = Assert.IsType<CreateChargeTaskAction>(Assert.Single(actions));
        Assert.Equal("SHUTTLE-01", charge.DeviceId);
        Assert.Equal("CHG-L02", charge.TargetStationCode);
    }

    [Fact]
    public void EvaluateWorkEligibility_DistinguishesIdleReadyInterruptibleChargingAndUnavailable()
    {
        var (_, store, _, scheduler) = CreateMultiChargerContext();
        var policy = new ChargingPolicy(
            lowBatteryThreshold: 20,
            criticalBatteryThreshold: 10,
            targetChargeLevel: 90,
            chargeInterruptibleThreshold: 50,
            idleChargeTriggerThreshold: 70,
            idleChargeDelayMinutes: 10);

        // 空闲 60% -> IdleReady
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 60));
        var idleReady = store.TryGet("SHUTTLE-01")!;
        Assert.Equal(ShuttleWorkEligibility.IdleReady, scheduler.EvaluateWorkEligibility(idleReady, policy));
        Assert.True(scheduler.CanAcceptNewWork(idleReady, policy));

        // 充电中 50.0%（等于可中断阈值，不满足严格大于）-> Unavailable
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Charging, new Position(1, 2, 1), 50.0, ChargingState.Charging));
        var chargingAtThreshold = store.TryGet("SHUTTLE-01")!;
        Assert.Equal(ShuttleWorkEligibility.Unavailable, scheduler.EvaluateWorkEligibility(chargingAtThreshold, policy));
        Assert.False(scheduler.CanAcceptNewWork(chargingAtThreshold, policy));

        // 充电中 50.1%（严格大于可中断阈值）-> InterruptibleCharging
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Charging, new Position(1, 2, 1), 50.1, ChargingState.Charging));
        var chargingAboveThreshold = store.TryGet("SHUTTLE-01")!;
        Assert.Equal(ShuttleWorkEligibility.InterruptibleCharging, scheduler.EvaluateWorkEligibility(chargingAboveThreshold, policy));
        Assert.False(scheduler.CanAcceptNewWork(chargingAboveThreshold, policy));

        // 空闲 19%（低于低电量阈值 20%）-> Unavailable
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 19));
        var lowBatteryIdle = store.TryGet("SHUTTLE-01")!;
        Assert.Equal(ShuttleWorkEligibility.Unavailable, scheduler.EvaluateWorkEligibility(lowBatteryIdle, policy));
        Assert.False(scheduler.CanAcceptNewWork(lowBatteryIdle, policy));
    }

    [Fact]
    public void EvaluateShuttles_IdleBelowIdleThresholdForDelayMinutes_CreatesIdleChargeTask()
    {
        var (topology, store, reservations, scheduler) = CreateMultiChargerContext();
        var policy = new ChargingPolicy(
            lowBatteryThreshold: 20,
            criticalBatteryThreshold: 10,
            targetChargeLevel: 90,
            chargeInterruptibleThreshold: 50,
            idleChargeTriggerThreshold: 70,
            idleChargeDelayMinutes: 10);
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();
        var t0 = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

        // 1. 电量 65%，空闲 9m59s -> 不触发闲时补电
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 65));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 5, 1), 85));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 3, 1), 85));
        var idleSince = new Dictionary<string, DateTimeOffset>
        {
            ["SHUTTLE-01"] = t0,
            ["SHUTTLE-02"] = t0,
            ["SHUTTLE-03"] = t0,
        };

        var beforeDelay = scheduler.EvaluateShuttles(
            topology, policy, perDevice,
            busyShuttleIds: new HashSet<string>(),
            activeChargeShuttleIds: new HashSet<string>(),
            reservedChargeTargetCoords: null,
            shuttleIdleSince: idleSince,
            now: t0.AddMinutes(9).AddSeconds(59),
            hasQueuedBusinessTasks: false);
        Assert.Empty(beforeDelay);

        // 2. 电量 65%，空闲满 10m0s -> 触发 CreateIdleChargeTaskAction（Priority == 10）
        var atDelay = scheduler.EvaluateShuttles(
            topology, policy, perDevice,
            busyShuttleIds: new HashSet<string>(),
            activeChargeShuttleIds: new HashSet<string>(),
            reservedChargeTargetCoords: null,
            shuttleIdleSince: idleSince,
            now: t0.AddMinutes(10),
            hasQueuedBusinessTasks: false);
        var idleAction = Assert.IsType<CreateIdleChargeTaskAction>(Assert.Single(atDelay));
        Assert.Equal("SHUTTLE-01", idleAction.DeviceId);
        Assert.Equal(BatteryChargeScheduler.IdleChargeTaskPriority, idleAction.Priority);
        Assert.Equal(10, idleAction.Priority);
        Assert.Equal("R2-C01-L01", idleAction.SourceCode);
        Assert.Equal("CHG-L1-A", idleAction.TargetStationCode);

        // 3. 存在待派业务任务时 -> 不触发闲时补电
        var withBusinessTasks = scheduler.EvaluateShuttles(
            topology, policy, perDevice,
            busyShuttleIds: new HashSet<string>(),
            activeChargeShuttleIds: new HashSet<string>(),
            reservedChargeTargetCoords: null,
            shuttleIdleSince: idleSince,
            now: t0.AddMinutes(15),
            hasQueuedBusinessTasks: true);
        Assert.Empty(withBusinessTasks);

        // 4. 电量 >= 70%（70%）即使空闲 20 分钟 -> 不触发闲时补电
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 70));
        var aboveThreshold = scheduler.EvaluateShuttles(
            topology, policy, perDevice,
            busyShuttleIds: new HashSet<string>(),
            activeChargeShuttleIds: new HashSet<string>(),
            reservedChargeTargetCoords: null,
            shuttleIdleSince: idleSince,
            now: t0.AddMinutes(20),
            hasQueuedBusinessTasks: false);
        Assert.Empty(aboveThreshold);

        // 5. 同轮评估中仅剩 1 个空闲充电桩（CHG-L1-B 被 SHUTTLE-03 占用）：
        //    SHUTTLE-01 满足闲时补电（65% 空闲 20m，且在拓扑顺序中靠前），SHUTTLE-02 低电量 15%（< 20%）
        //    -> 低电量强制充电必须优先抢占唯一充电桩 CHG-L1-A，闲时补电不得抢占
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-03", null, new GridCoord(1, 1, 4), out _));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Charging, new Position(1, 4, 1), 40, ChargingState.Charging));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 65));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 5, 1), 15));

        var priorityActions = scheduler.EvaluateShuttles(
            topology, policy, perDevice,
            busyShuttleIds: new HashSet<string>(),
            activeChargeShuttleIds: new HashSet<string>(),
            reservedChargeTargetCoords: null,
            shuttleIdleSince: idleSince,
            now: t0.AddMinutes(20),
            hasQueuedBusinessTasks: false);
        var lowBatteryAction = Assert.IsType<CreateChargeTaskAction>(Assert.Single(priorityActions));
        Assert.Equal("SHUTTLE-02", lowBatteryAction.DeviceId);
        Assert.Equal("CHG-L1-A", lowBatteryAction.TargetStationCode);
    }
}
