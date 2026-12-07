using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class ChargingStandbyEvaluatorTests
{
    private static WcsGridTopology CreateBottleneckChargerTopology(bool frontCellIsBuffer = false)
    {
        // 单入口瓶颈充电桩布局（1 层 3 排 4 列）：
        // Row 1: (1,1) HoistAccess(LIFT-01) -- (1,2) Aisle -- (1,3) Aisle -- (1,4) Aisle(支路拐角)
        //           |                             |              |              |
        // Row 2: (2,1) Location             -- (2,2) Location  (无东通)      (2,4) Aisle或Buffer（充电桩门口唯一格）
        //           |                             |                             |
        // Row 3: (3,1) Aisle                -- (3,2) Buffer(安全待命格)        (3,4) ChargingStation(仅北通(2,4))
        // 注意：(3,4) 只能经 (2,4) -> (1,4) -> (1,3) 接入主网，(2,4) 与 (1,4) 都是充电桩必经割点！
        var warehouse = new Warehouse("瓶颈充电桩测试仓", 3, 4, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South),
            new(1, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South),
            new(1, 1, 1, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 1, 4, GridCellKind.Aisle, GridDirection.West | GridDirection.South),

            new(1, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South),
            new(1, 1, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.West | GridDirection.South),
            new(1, 1, 2, 3, GridCellKind.Location, GridDirection.None),
            new(1, 1, 2, 4, frontCellIsBuffer ? GridCellKind.Buffer : GridCellKind.Aisle, GridDirection.North | GridDirection.South),

            new(1, 1, 3, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.East),
            new(1, 1, 3, 2, GridCellKind.Buffer, GridDirection.North | GridDirection.West),
            new(1, 1, 3, 3, GridCellKind.Location, GridDirection.None),
            new(1, 1, 3, 4, GridCellKind.ChargingStation, GridDirection.North),
        };

        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 3, 4, 1, 95),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 1, 1, 15),
            new(1, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
        };
        var stations = new List<ChargingStation> { new(1, "CHG-L01", 1, 3, 4) };
        var buffers = new List<BufferPosition> { new(1, "BUF-SAFE", 1, 3, 2, 1) };
        if (frontCellIsBuffer)
            buffers.Add(new BufferPosition(1, "BUF-DOOR", 1, 2, 4, 1));

        return WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);
    }

    [Fact]
    public void SelectSafeStandbyCoord_BottleneckChargerDoorAndCorridor_SkipsAllCutVerticesAndPicksSafeCell()
    {
        var topology = CreateBottleneckChargerTopology(frontCellIsBuffer: true);
        var planner = new RoutePlanner();

        // 门口 (2,4) 是距离最近的 Buffer，(1,4) 与 (1,3) 也是必经瓶颈格；必须全部跳过，选中安全缓冲位 (3,2)
        var selected = ChargingStandbyEvaluator.SelectSafeStandbyCoord(
            topology,
            planner,
            stationCoord: new GridCoord(1, 3, 4),
            occupiedCellsByOthers: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthers: new HashSet<GridCoord> { new(1, 2, 1) },
            occupiedChargingStationsByOthers: new HashSet<GridCoord>(),
            claimedStandbyThisTick: new HashSet<GridCoord>(),
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 2, 1) });

        Assert.Equal(new GridCoord(1, 3, 2), selected);
    }

    [Fact]
    public void SelectSafeStandbyCoord_TwoEntranceChargerWithOneEntranceOccupied_SkipsSecondEntrance()
    {
        // 双入口充电桩 (1,1) 连着 (1,2) 与 (2,1)；SHUTTLE-02 物理停在 (1,2)，
        // 若 SHUTTLE-01 离桩停到 (2,1) 会将充电桩彻底封死，因此必须跳过 (2,1) 改选 (2,3)
        var warehouse = new Warehouse("双入口合围测试仓", 2, 3, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South),
            new(1, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South),
            new(1, 1, 1, 3, GridCellKind.Location, GridDirection.West | GridDirection.South),
            new(1, 1, 2, 1, GridCellKind.Buffer, GridDirection.North | GridDirection.East),
            new(1, 1, 2, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.West | GridDirection.East),
            new(1, 1, 2, 3, GridCellKind.Aisle, GridDirection.North | GridDirection.West),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 95),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 1, 2, 1, 50),
        };
        var topology = WcsGridTopology.Build(
            warehouse, version, cells, devices,
            [new ChargingStation(1, "CHG-L01", 1, 1, 1)],
            [new BufferPosition(1, "BUF-DOOR", 1, 2, 1, 1)]);

        var selected = ChargingStandbyEvaluator.SelectSafeStandbyCoord(
            topology,
            new RoutePlanner(),
            stationCoord: new GridCoord(1, 1, 1),
            occupiedCellsByOthers: new HashSet<GridCoord> { new(1, 1, 2) },
            physicalCellsByOthers: new HashSet<GridCoord> { new(1, 1, 2) },
            occupiedChargingStationsByOthers: new HashSet<GridCoord>(),
            claimedStandbyThisTick: new HashSet<GridCoord>(),
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 1, 2) });

        Assert.NotNull(selected);
        Assert.NotEqual(new GridCoord(1, 2, 1), selected.Value);
        Assert.NotEqual(new GridCoord(1, 2, 2), selected.Value);
        Assert.Equal(new GridCoord(1, 2, 3), selected.Value);
    }

    [Fact]
    public void SelectSafeStandbyCoord_AllStandbyCellsWouldSealCharger_ReturnsNullAndTriggersStandbyUnavailable()
    {
        // 极端单线布局：Charger(1,1) -- Aisle(1,2) -- Location(1,3)，唯一的非库位待命格 (1,2) 会把充电桩与库位完全隔断
        var warehouse = new Warehouse("极窄单线仓", 1, 3, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.ChargingStation, GridDirection.East),
            new(1, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 1, 3, GridCellKind.Location, GridDirection.West),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 95),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 1, 3, 1, 15),
        };
        var topology = WcsGridTopology.Build(
            warehouse, version, cells, devices,
            [new ChargingStation(1, "CHG-L01", 1, 1, 1)],
            []);

        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 95, ChargingState.FullyCharged));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 3, 1), 15));

        var reservations = new SpaceReservationManager(time);
        reservations.RegisterPhysicalCell("SHUTTLE-01", new GridCoord(1, 1, 1));
        reservations.RegisterPhysicalCell("SHUTTLE-02", new GridCoord(1, 3, 1));
        var planner = new RoutePlanner();
        var hoistScheduler = new HoistScheduler(planner, reservations, store);
        var scheduler = new BatteryChargeScheduler(store, reservations, planner, hoistScheduler);

        var actions = scheduler.EvaluateShuttles(
            topology,
            new ChargingPolicy(20, 10, 90),
            new Dictionary<string, ChargingPolicy>(),
            new HashSet<string>(),
            new HashSet<string>());

        Assert.Contains(actions, a => a is StandbyUnavailableAction { DeviceId: "SHUTTLE-01", Layer: 1 });
        Assert.DoesNotContain(actions, a => a is CreateLeaveChargerTaskAction { DeviceId: "SHUTTLE-01" });
    }

    [Fact]
    public void EvaluateShuttles_TwoShuttlesLeaveSameLayerInSameTick_DoNotJointlyBlockCharger()
    {
        // 同层两个充电桩 (1,1) 与 (1,5)，中间 (1,2) 与 (2,1) 为 (1,1) 的双出口，
        // (1,4) 与 (2,5) 为 (1,5) 的双出口，底排 (3,2)/(3,3)/(3,4) 是宽阔安全过道与缓冲位
        var warehouse = new Warehouse("双车同轮离桩仓", 3, 5, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South),
            new(1, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 1, 3, GridCellKind.Location, GridDirection.West | GridDirection.East | GridDirection.South),
            new(1, 1, 1, 4, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 1, 5, GridCellKind.ChargingStation, GridDirection.West | GridDirection.South),

            new(1, 1, 2, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.South),
            new(1, 1, 2, 2, GridCellKind.Location, GridDirection.None),
            new(1, 1, 2, 3, GridCellKind.Aisle, GridDirection.North | GridDirection.South),
            new(1, 1, 2, 4, GridCellKind.Location, GridDirection.None),
            new(1, 1, 2, 5, GridCellKind.Aisle, GridDirection.North | GridDirection.South),

            new(1, 1, 3, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.East),
            new(1, 1, 3, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.West | GridDirection.East),
            new(1, 1, 3, 4, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 3, 5, GridCellKind.Aisle, GridDirection.North | GridDirection.West),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 95),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 1, 5, 1, 95),
            new(1, "SHUTTLE-03", DeviceKind.Shuttle, 5103, 1, 3, 1, 15),
        };
        var topology = WcsGridTopology.Build(
            warehouse, version, cells, devices,
            [new ChargingStation(1, "CHG-A", 1, 1, 1), new ChargingStation(1, "CHG-B", 1, 1, 5)],
            [new BufferPosition(1, "BUF-C", 1, 3, 3, 1)]);

        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 95, ChargingState.FullyCharged));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 5, 1), 95, ChargingState.FullyCharged));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 3, 1), 15));

        var reservations = new SpaceReservationManager(time);
        reservations.RegisterPhysicalCell("SHUTTLE-01", new GridCoord(1, 1, 1));
        reservations.RegisterPhysicalCell("SHUTTLE-02", new GridCoord(1, 5, 1));
        reservations.RegisterPhysicalCell("SHUTTLE-03", new GridCoord(1, 3, 1));
        var planner = new RoutePlanner();
        var hoistScheduler = new HoistScheduler(planner, reservations, store);
        var scheduler = new BatteryChargeScheduler(store, reservations, planner, hoistScheduler);

        var actions = scheduler.EvaluateShuttles(
            topology,
            new ChargingPolicy(20, 10, 90),
            new Dictionary<string, ChargingPolicy>(),
            new HashSet<string>(),
            new HashSet<string>());

        var leaves = actions.OfType<CreateLeaveChargerTaskAction>().ToList();
        Assert.Equal(2, leaves.Count);

        var targets = leaves.Select(l =>
        {
            Assert.True(topology.TryResolveCode(l.TargetStandbyCode, out var c));
            return c;
        }).ToHashSet();

        // 两车落位后，SHUTTLE-03 从 (1,3) 避开两车停靠格仍必须能够到达 CHG-A (1,1) 与 CHG-B (1,5)
        var pathToA = planner.FindPath(
            topology, new GridCoord(1, 1, 3), new GridCoord(1, 1, 1), isLoaded: false,
            new HashSet<GridCoord>(), new HashSet<GridCoord>(), targets,
            preferConflictFree: true, allowFallbackOnDynamicBlock: false, avoidGoalIfDynamicBlocked: true);
        var pathToB = planner.FindPath(
            topology, new GridCoord(1, 1, 3), new GridCoord(1, 1, 5), isLoaded: false,
            new HashSet<GridCoord>(), new HashSet<GridCoord>(), targets,
            preferConflictFree: true, allowFallbackOnDynamicBlock: false, avoidGoalIfDynamicBlocked: true);

        Assert.NotNull(pathToA);
        Assert.NotNull(pathToB);
    }
}
