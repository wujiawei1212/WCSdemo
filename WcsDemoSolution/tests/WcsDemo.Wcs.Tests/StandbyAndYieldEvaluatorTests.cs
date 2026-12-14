using WcsDemo.Domain.Layout;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class StandbyAndYieldEvaluatorTests
{
    private static readonly HashSet<GridCoord> EmptyCoords = [];

    [Fact]
    public void SelectSafeConveyorStandbyCoord_BottleneckConveyorDoor_SkipsCutVerticesAndPicksSafeStandbyCell()
    {
        // 单入口瓶颈输送线布局（1 层 3 排 4 列）：
        // Row 1: (1,1) HoistAccess(LIFT-01) -- (1,2) Aisle -- (1,3) Aisle(支路割点) -- (1,4) Aisle(支路拐角割点)
        //           |                             |                                      |
        // Row 2: (2,1) Location             -- (2,2) Location  (2,3) None             (2,4) Buffer(输送线门口割点)
        //           |                             |                                      |
        // Row 3: (3,1) Aisle                -- (3,2) Buffer(安全待命格)  (3,3) None    (3,4) Conveyor(仅北通(2,4))
        var warehouse = new Warehouse("瓶颈输送线测试仓", 3, 4, 1);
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
            new(1, 1, 2, 4, GridCellKind.Buffer, GridDirection.North | GridDirection.South),

            new(1, 1, 3, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.East),
            new(1, 1, 3, 2, GridCellKind.Buffer, GridDirection.North | GridDirection.West),
            new(1, 1, 3, 3, GridCellKind.Location, GridDirection.None),
            new(1, 1, 3, 4, GridCellKind.Conveyor, GridDirection.North),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 3, 4, 1, 90),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 1, 1, 80),
            new(1, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            new(1, "CONV-01", DeviceKind.Conveyor, 5401, 3, 4, 1),
        };
        var buffers = new List<BufferPosition>
        {
            new(1, "BUF-DOOR", 1, 2, 4, 1),
            new(1, "BUF-SAFE", 1, 3, 2, 1),
        };
        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, [], buffers);

        var selected = StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord(
            topology,
            new RoutePlanner(),
            conveyorCoord: new GridCoord(1, 3, 4),
            occupiedCellsByOthers: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthers: new HashSet<GridCoord> { new(1, 2, 1) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyorsByOthers: EmptyCoords,
            claimedStandbyThisTick: EmptyCoords,
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 2, 1) },
            blockedCargoCells: EmptyCoords);

        Assert.Equal(new GridCoord(1, 3, 2), selected);
    }

    [Fact]
    public void SelectSafeConveyorStandbyCoord_ProtectsBothConveyorAndChargingStation_SkipsChargerDoor()
    {
        // 本层同时存在输送线 (1,1) 与单入口瓶颈充电桩 (1,3)：
        // Row 1: (1,1) Conveyor(E|S) -- (1,2) Buffer[BUF-CHG-DOOR](W|E|S) -- (1,3) ChargingStation[CHG-01](W)
        //           |                      |
        // Row 2: (2,1) Location(N|E) -- (2,2) Aisle(N|W|E)                -- (2,3) Buffer[BUF-SAFE](W)
        // (1,2) 离输送线最近且为 Buffer，但会彻底封死充电桩 (1,3) 唯一入口，必须跳过并选中 (2,3)。
        var warehouse = new Warehouse("输送线与充电桩双保护仓", 2, 3, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Conveyor, GridDirection.East | GridDirection.South),
            new(1, 1, 1, 2, GridCellKind.Buffer, GridDirection.West | GridDirection.East | GridDirection.South),
            new(1, 1, 1, 3, GridCellKind.ChargingStation, GridDirection.West),

            new(1, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East),
            new(1, 1, 2, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.West | GridDirection.East),
            new(1, 1, 2, 3, GridCellKind.Buffer, GridDirection.West),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 90),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 1, 1, 40),
            new(1, "CONV-01", DeviceKind.Conveyor, 5401, 1, 1, 1),
        };
        var stations = new List<ChargingStation> { new(1, "CHG-01", 1, 1, 3) };
        var buffers = new List<BufferPosition>
        {
            new(1, "BUF-CHG-DOOR", 1, 1, 2, 1),
            new(1, "BUF-SAFE", 1, 2, 3, 1),
        };
        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);

        var selected = StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord(
            topology,
            new RoutePlanner(),
            conveyorCoord: new GridCoord(1, 1, 1),
            occupiedCellsByOthers: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthers: new HashSet<GridCoord> { new(1, 2, 1) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyorsByOthers: EmptyCoords,
            claimedStandbyThisTick: EmptyCoords,
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 2, 1) },
            blockedCargoCells: EmptyCoords);

        Assert.Equal(new GridCoord(1, 2, 3), selected);
    }

    [Fact]
    public void SelectSafeConveyorStandbyCoord_PrefersEmptyBufferOrAisleOverCargoOccupiedBuffer()
    {
        // 同层两个安全缓冲位：(1,3) 近处含暂存货物，(2,3) 远处为空；另有安全空过道 (1,2)/(2,2)
        // Row 1: (1,1) Conveyor(E|S) -- (1,2) Aisle(W|E|S) -- (1,3) Buffer[BUF-NEAR](W|S)
        //           |                      |                     |
        // Row 2: (2,1) Location(N|E) -- (2,2) Aisle(N|W|E) -- (2,3) Buffer[BUF-FAR](N|W)
        var warehouse = new Warehouse("缓冲位货物避让测试仓", 2, 3, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Conveyor, GridDirection.East | GridDirection.South),
            new(1, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South),
            new(1, 1, 1, 3, GridCellKind.Buffer, GridDirection.West | GridDirection.South),

            new(1, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East),
            new(1, 1, 2, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.West | GridDirection.East),
            new(1, 1, 2, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.West),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 90),
            new(1, "CONV-01", DeviceKind.Conveyor, 5401, 1, 1, 1),
        };
        var buffers = new List<BufferPosition>
        {
            new(1, "BUF-NEAR", 1, 1, 3, 1),
            new(1, "BUF-FAR", 1, 2, 3, 1),
        };
        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, [], buffers);
        var planner = new RoutePlanner();

        // 场景 1：近处缓冲位 (1,3) 含货物，远处缓冲位 (2,3) 为空 -> 优先选空缓冲位 (2,3)
        var selectedEmptyBuffer = StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord(
            topology,
            planner,
            conveyorCoord: new GridCoord(1, 1, 1),
            occupiedCellsByOthers: EmptyCoords,
            physicalCellsByOthers: EmptyCoords,
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyorsByOthers: EmptyCoords,
            claimedStandbyThisTick: EmptyCoords,
            otherShuttlesOnSameLayer: EmptyCoords,
            blockedCargoCells: new HashSet<GridCoord> { new(1, 1, 3) });

        Assert.Equal(new GridCoord(1, 2, 3), selectedEmptyBuffer);

        // 场景 2：两个缓冲位均含货物 -> 优先选空过道而非含货缓冲位
        var selectedEmptyAisle = StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord(
            topology,
            planner,
            conveyorCoord: new GridCoord(1, 1, 1),
            occupiedCellsByOthers: EmptyCoords,
            physicalCellsByOthers: EmptyCoords,
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyorsByOthers: EmptyCoords,
            claimedStandbyThisTick: EmptyCoords,
            otherShuttlesOnSameLayer: EmptyCoords,
            blockedCargoCells: new HashSet<GridCoord> { new(1, 1, 3), new(1, 2, 3) });

        Assert.NotNull(selectedEmptyAisle);
        Assert.NotEqual(new GridCoord(1, 1, 3), selectedEmptyAisle.Value);
        Assert.NotEqual(new GridCoord(1, 2, 3), selectedEmptyAisle.Value);
        Assert.True(topology.TryGetCell(selectedEmptyAisle.Value, out var aisleCell) && aisleCell.Kind == GridCellKind.Aisle);
    }

    [Fact]
    public void SelectSafeConveyorStandbyCoord_AllCandidatesWouldIsolateConveyor_ReturnsNull()
    {
        // 单出口死胡同：Conveyor(1,1) -- Aisle(1,2) -- Location(1,3)
        // 唯一待命格 (1,2) 会彻底封死输送线对外连通，应返回 null
        var warehouse = new Warehouse("单线死胡同输送线仓", 1, 3, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Conveyor, GridDirection.East),
            new(1, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 1, 3, GridCellKind.Location, GridDirection.West),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 90),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 1, 3, 1, 80),
            new(1, "CONV-01", DeviceKind.Conveyor, 5401, 1, 1, 1),
        };
        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, [], []);

        var selected = StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord(
            topology,
            new RoutePlanner(),
            conveyorCoord: new GridCoord(1, 1, 1),
            occupiedCellsByOthers: new HashSet<GridCoord> { new(1, 1, 3) },
            physicalCellsByOthers: new HashSet<GridCoord> { new(1, 1, 3) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyorsByOthers: EmptyCoords,
            claimedStandbyThisTick: EmptyCoords,
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 1, 3) },
            blockedCargoCells: EmptyCoords);

        Assert.Null(selected);
    }

    [Fact]
    public void SelectSafeYieldCoord_CorridorBlockedByIdleShuttle_MovesOffPathAndUnblocksBlockedTask()
    {
        // 窄走廊 (1,2,1)->(1,2,2)->(1,2,3)->(1,2,4) 被位于 (1,2,2) 的空闲车挡住，
        // 旁边有侧向空库位 (1,3,2) 与路径前方格 (1,2,3)；
        // 验证绝不选路径上的 (1,2,3)，精准选中 (1,3,2)，且移走后被堵车可畅通到达 (1,2,4)。
        var warehouse = new Warehouse("窄走廊空闲让道仓", 3, 4, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Location, GridDirection.None),
            new(1, 1, 1, 2, GridCellKind.Location, GridDirection.None),
            new(1, 1, 1, 3, GridCellKind.Location, GridDirection.None),
            new(1, 1, 1, 4, GridCellKind.Location, GridDirection.None),

            new(1, 1, 2, 1, GridCellKind.Aisle, GridDirection.East),
            new(1, 1, 2, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South),
            new(1, 1, 2, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 2, 4, GridCellKind.Location, GridDirection.West),

            new(1, 1, 3, 1, GridCellKind.Location, GridDirection.None),
            new(1, 1, 3, 2, GridCellKind.Location, GridDirection.North),
            new(1, 1, 3, 3, GridCellKind.Location, GridDirection.None),
            new(1, 1, 3, 4, GridCellKind.Location, GridDirection.None),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 90),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 2, 1, 90),
        };
        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, [], []);
        var planner = new RoutePlanner();

        var blockedPath = new HashSet<GridCoord>
        {
            new(1, 2, 1),
            new(1, 2, 2),
            new(1, 2, 3),
            new(1, 2, 4),
        };

        var selected = StandbyAndYieldEvaluator.SelectSafeYieldCoord(
            topology,
            planner,
            blockerCoord: new GridCoord(1, 2, 2),
            blockedShuttleCoord: new GridCoord(1, 2, 1),
            blockedTaskTarget: new GridCoord(1, 2, 4),
            blockedTaskIsLoaded: true,
            blockedTaskPathCells: blockedPath,
            occupiedCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthersOfBlockedShuttle: new HashSet<GridCoord> { new(1, 2, 2) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyors: EmptyCoords,
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 2, 1) },
            blockedCargoCells: EmptyCoords);

        Assert.Equal(new GridCoord(1, 3, 2), selected);

        // 验证让道车停到 (1,3,2) 后，被堵车从 (1,2,1) 可载货无阻挡到达 (1,2,4)
        var unblockedPath = planner.FindPath(
            topology,
            start: new GridCoord(1, 2, 1),
            goal: new GridCoord(1, 2, 4),
            isLoaded: true,
            blockedCargoCells: EmptyCoords,
            occupiedChargingStations: EmptyCoords,
            dynamicAvoidCells: new HashSet<GridCoord> { selected!.Value },
            preferConflictFree: true,
            allowFallbackOnDynamicBlock: false,
            avoidGoalIfDynamicBlocked: true,
            allowHoistAccess: false);

        Assert.NotNull(unblockedPath);
        Assert.Equal(new GridCoord(1, 2, 4), unblockedPath[^1]);
    }

    [Fact]
    public void SelectSafeYieldCoord_NeverEntersHoistAccessOrHoistWaitingCellOrBlocksHoistCorridor()
    {
        // 挡路车位于 (2,2)，其可达非路径格包含：
        // - (1,1) HoistAccess(LIFT-02) 与 (1,2) LIFT-02 外侧等候格（直接相邻挡路车）
        // - (3,2) LIFT-01 通往主过道的唯一瓶颈格（LIFT-01 井道在 (4,1)，等候格在 (4,2)）
        // - (1,3) 安全空库位（当 includeSafeCell=true 时连通 (2,3)，否则断开）
        WcsGridTopology BuildTopology(bool includeSafeCell)
        {
            var warehouse = new Warehouse("提升机严格禁入让道仓", 4, 4, 1);
            var version = new LayoutVersion(1, 1, "{}");
            var cells = new List<GridCell>
            {
                new(1, 1, 1, 1, GridCellKind.HoistAccess, GridDirection.East),
                new(1, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.South),
                new(1, 1, 1, 3, GridCellKind.Location, includeSafeCell ? GridDirection.South : GridDirection.None),
                new(1, 1, 1, 4, GridCellKind.Location, GridDirection.None),

                new(1, 1, 2, 1, GridCellKind.Aisle, GridDirection.East),
                new(1, 1, 2, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West),
                new(1, 1, 2, 3, GridCellKind.Aisle, includeSafeCell
                    ? GridDirection.North | GridDirection.East | GridDirection.West
                    : GridDirection.East | GridDirection.West),
                new(1, 1, 2, 4, GridCellKind.Location, GridDirection.West),

                new(1, 1, 3, 1, GridCellKind.Location, GridDirection.None),
                new(1, 1, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.South),
                new(1, 1, 3, 3, GridCellKind.Location, GridDirection.None),
                new(1, 1, 3, 4, GridCellKind.Location, GridDirection.None),

                new(1, 1, 4, 1, GridCellKind.HoistAccess, GridDirection.East),
                new(1, 1, 4, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.West),
                new(1, 1, 4, 3, GridCellKind.Location, GridDirection.None),
                new(1, 1, 4, 4, GridCellKind.Location, GridDirection.None),
            };
            var devices = new List<DeviceInstance>
            {
                new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 90),
                new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 2, 1, 90),
                new(1, "LIFT-01", DeviceKind.Lift, 5301, 4, 1, 1),
                new(1, "LIFT-02", DeviceKind.Lift, 5302, 1, 1, 1),
            };
            return WcsGridTopology.Build(warehouse, version, cells, devices, [], []);
        }

        var blockedPath = new HashSet<GridCoord>
        {
            new(1, 2, 1),
            new(1, 2, 2),
            new(1, 2, 3),
            new(1, 2, 4),
        };
        var planner = new RoutePlanner();

        // 存在安全空库位 (1,3) 时：严格排除 (1,1)/(1,2)/(3,2)/(4,2)/(4,1)，仅选中 (1,3)
        var selectedWithSafe = StandbyAndYieldEvaluator.SelectSafeYieldCoord(
            BuildTopology(includeSafeCell: true),
            planner,
            blockerCoord: new GridCoord(1, 2, 2),
            blockedShuttleCoord: new GridCoord(1, 2, 1),
            blockedTaskTarget: new GridCoord(1, 2, 4),
            blockedTaskIsLoaded: false,
            blockedTaskPathCells: blockedPath,
            occupiedCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthersOfBlockedShuttle: new HashSet<GridCoord> { new(1, 2, 2) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyors: EmptyCoords,
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 2, 1) },
            blockedCargoCells: EmptyCoords);

        Assert.Equal(new GridCoord(1, 1, 3), selectedWithSafe);

        // 移除安全格后：绝不为了凑数而进入井道格/等候格或封死提升机瓶颈通道，必须返回 null
        var selectedWithoutSafe = StandbyAndYieldEvaluator.SelectSafeYieldCoord(
            BuildTopology(includeSafeCell: false),
            planner,
            blockerCoord: new GridCoord(1, 2, 2),
            blockedShuttleCoord: new GridCoord(1, 2, 1),
            blockedTaskTarget: new GridCoord(1, 2, 4),
            blockedTaskIsLoaded: false,
            blockedTaskPathCells: blockedPath,
            occupiedCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthersOfBlockedShuttle: new HashSet<GridCoord> { new(1, 2, 2) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyors: EmptyCoords,
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 2, 1) },
            blockedCargoCells: EmptyCoords);

        Assert.Null(selectedWithoutSafe);
    }

    [Fact]
    public void SelectSafeYieldCoord_NeverBlocksNearbyConveyorOrChargingStation()
    {
        // Row 1: (1,1) Conveyor[CONV-01](E) -- (1,2) Aisle[封输送线](W|S)   (1,3) Aisle[封充电桩](E|S) -- (1,4) ChargingStation[CHG-01](W)   (1,5) None
        //                                          |                            |
        // Row 2: (2,1) Aisle[Blocked](E)    -- (2,2) Aisle[Blocker](N|E|W) -- (2,3) Aisle(N|E|W)       -- (2,4) Location[Target](W|E)     -- (2,5) Buffer[稍远安全格](W)
        // 近格 (1,2) 封死输送线，近格 (1,3) 封死充电桩，必须全部跳过并选中稍远的安全格 (2,5)。
        var warehouse = new Warehouse("让道不封输送线与充电桩仓", 2, 5, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Conveyor, GridDirection.East),
            new(1, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.South),
            new(1, 1, 1, 3, GridCellKind.Aisle, GridDirection.East | GridDirection.South),
            new(1, 1, 1, 4, GridCellKind.ChargingStation, GridDirection.West),
            new(1, 1, 1, 5, GridCellKind.Location, GridDirection.None),

            new(1, 1, 2, 1, GridCellKind.Aisle, GridDirection.East),
            new(1, 1, 2, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West),
            new(1, 1, 2, 3, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West),
            new(1, 1, 2, 4, GridCellKind.Location, GridDirection.West | GridDirection.East),
            new(1, 1, 2, 5, GridCellKind.Buffer, GridDirection.West),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 90),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 2, 1, 90),
            new(1, "CONV-01", DeviceKind.Conveyor, 5401, 1, 1, 1),
        };
        var stations = new List<ChargingStation> { new(1, "CHG-01", 1, 1, 4) };
        var buffers = new List<BufferPosition> { new(1, "BUF-FAR-SAFE", 1, 2, 5, 1) };
        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);

        var blockedPath = new HashSet<GridCoord>
        {
            new(1, 2, 1),
            new(1, 2, 2),
            new(1, 2, 3),
            new(1, 2, 4),
        };

        var selected = StandbyAndYieldEvaluator.SelectSafeYieldCoord(
            topology,
            new RoutePlanner(),
            blockerCoord: new GridCoord(1, 2, 2),
            blockedShuttleCoord: new GridCoord(1, 2, 1),
            blockedTaskTarget: new GridCoord(1, 2, 4),
            blockedTaskIsLoaded: false,
            blockedTaskPathCells: blockedPath,
            occupiedCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthersOfBlockedShuttle: new HashSet<GridCoord> { new(1, 2, 2) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyors: EmptyCoords,
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 2, 1) },
            blockedCargoCells: EmptyCoords);

        Assert.Equal(new GridCoord(1, 2, 5), selected);
    }

    [Fact]
    public void SelectSafeYieldCoord_OccupiedSoleHoistWaitingCell_StillProtectsHoistCorridorBottleneck()
    {
        // LIFT-01 位于 (4,1)，唯一外侧等候格 (4,2) 当前已被他车 SHUTTLE-03 物理占用，
        // (3,2) 是提升机与主过道的唯一瓶颈格，(1,3) 为安全空库位（当 includeSafeCell=false 时断开）。
        // 即使 (4,2) 已被占用，仍必须保护提升机通道，绝不能让挡路车停到 (3,2) 把提升机和 SHUTTLE-03 一并困死。
        WcsGridTopology BuildTopology(bool includeSafeCell)
        {
            var warehouse = new Warehouse("占格提升机瓶颈保护仓", 4, 4, 1);
            var version = new LayoutVersion(1, 1, "{}");
            var cells = new List<GridCell>
            {
                new(1, 1, 1, 1, GridCellKind.Location, GridDirection.None),
                new(1, 1, 1, 2, GridCellKind.Location, GridDirection.None),
                new(1, 1, 1, 3, GridCellKind.Location, includeSafeCell ? GridDirection.South : GridDirection.None),
                new(1, 1, 1, 4, GridCellKind.Location, GridDirection.None),

                new(1, 1, 2, 1, GridCellKind.Aisle, GridDirection.East),
                new(1, 1, 2, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South),
                new(1, 1, 2, 3, GridCellKind.Aisle, includeSafeCell
                    ? GridDirection.North | GridDirection.West | GridDirection.East
                    : GridDirection.West | GridDirection.East),
                new(1, 1, 2, 4, GridCellKind.Location, GridDirection.West),

                new(1, 1, 3, 1, GridCellKind.Location, GridDirection.None),
                new(1, 1, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.South),
                new(1, 1, 3, 3, GridCellKind.Location, GridDirection.None),
                new(1, 1, 3, 4, GridCellKind.Location, GridDirection.None),

                new(1, 1, 4, 1, GridCellKind.HoistAccess, GridDirection.East),
                new(1, 1, 4, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.West),
                new(1, 1, 4, 3, GridCellKind.Location, GridDirection.None),
                new(1, 1, 4, 4, GridCellKind.Location, GridDirection.None),
            };
            var devices = new List<DeviceInstance>
            {
                new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 90),
                new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 2, 1, 90),
                new(1, "SHUTTLE-03", DeviceKind.Shuttle, 5103, 4, 2, 1, 90),
                new(1, "LIFT-01", DeviceKind.Lift, 5301, 4, 1, 1),
            };
            return WcsGridTopology.Build(warehouse, version, cells, devices, [], []);
        }

        var blockedPath = new HashSet<GridCoord>
        {
            new(1, 2, 1),
            new(1, 2, 2),
            new(1, 2, 3),
            new(1, 2, 4),
        };
        var occupiedAndPhysicalByOthers = new HashSet<GridCoord> { new(1, 2, 1), new(1, 4, 2) };
        var planner = new RoutePlanner();

        // 存在安全格 (1,3) 时：必须跳过更近的提升机瓶颈格 (3,2)，改选 (1,3)
        var selectedWithSafe = StandbyAndYieldEvaluator.SelectSafeYieldCoord(
            BuildTopology(includeSafeCell: true),
            planner,
            blockerCoord: new GridCoord(1, 2, 2),
            blockedShuttleCoord: new GridCoord(1, 2, 1),
            blockedTaskTarget: new GridCoord(1, 2, 4),
            blockedTaskIsLoaded: false,
            blockedTaskPathCells: blockedPath,
            occupiedCellsByOthersOfBlocker: occupiedAndPhysicalByOthers,
            physicalCellsByOthersOfBlocker: occupiedAndPhysicalByOthers,
            physicalCellsByOthersOfBlockedShuttle: new HashSet<GridCoord> { new(1, 2, 2), new(1, 4, 2) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyors: EmptyCoords,
            otherShuttlesOnSameLayer: occupiedAndPhysicalByOthers,
            blockedCargoCells: EmptyCoords);

        Assert.Equal(new GridCoord(1, 1, 3), selectedWithSafe);

        // 移除安全格后：绝不能退化选中 (3,2)，必须返回 null
        var selectedWithoutSafe = StandbyAndYieldEvaluator.SelectSafeYieldCoord(
            BuildTopology(includeSafeCell: false),
            planner,
            blockerCoord: new GridCoord(1, 2, 2),
            blockedShuttleCoord: new GridCoord(1, 2, 1),
            blockedTaskTarget: new GridCoord(1, 2, 4),
            blockedTaskIsLoaded: false,
            blockedTaskPathCells: blockedPath,
            occupiedCellsByOthersOfBlocker: occupiedAndPhysicalByOthers,
            physicalCellsByOthersOfBlocker: occupiedAndPhysicalByOthers,
            physicalCellsByOthersOfBlockedShuttle: new HashSet<GridCoord> { new(1, 2, 2), new(1, 4, 2) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyors: EmptyCoords,
            otherShuttlesOnSameLayer: occupiedAndPhysicalByOthers,
            blockedCargoCells: EmptyCoords);

        Assert.Null(selectedWithoutSafe);
    }

    [Fact]
    public void SelectSafeYieldCoord_BlockerStartsOnOccupiedConveyor_UnblocksFullPathPrioritizesUnblockingCell()
    {
        // 挡路车 SHUTTLE-02 位于被占用的输送线 (2,2)（在 occupiedConveyors 中），
        // 被堵车 SHUTTLE-01 在 (2,1) 前往 (2,4)，另一车 SHUTTLE-03 停在 (2,3)；
        // 存在绕行通道 (2,2)->(1,2)->(1,3)->(1,4)->(2,4)：
        // - 候选 (1,2) 是 Buffer（Tier 0、CellKindRank=0），但停到 (1,2) 会堵死绕行通道，unblocksFullPath=false；
        // - 候选 (3,2) 是 Location（Tier 2、CellKindRank=2），但移到 (3,2) 后 (2,2) 腾空且绕行畅通，unblocksFullPath=true。
        // 必须保证 physicalAfterYield 不会把 blockerCoord (2,2) 重新加回，从而让 unblocksFullPath 优先选中 (3,2)。
        var warehouse = new Warehouse("占输送线让道打通路径仓", 3, 4, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Location, GridDirection.None),
            new(1, 1, 1, 2, GridCellKind.Buffer, GridDirection.South | GridDirection.East),
            new(1, 1, 1, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 1, 4, GridCellKind.Aisle, GridDirection.West | GridDirection.South),

            new(1, 1, 2, 1, GridCellKind.Aisle, GridDirection.East),
            new(1, 1, 2, 2, GridCellKind.Conveyor, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 2, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 2, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West),

            new(1, 1, 3, 1, GridCellKind.Location, GridDirection.None),
            new(1, 1, 3, 2, GridCellKind.Location, GridDirection.North),
            new(1, 1, 3, 3, GridCellKind.Location, GridDirection.None),
            new(1, 1, 3, 4, GridCellKind.Location, GridDirection.None),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 90),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 2, 1, 90),
            new(1, "SHUTTLE-03", DeviceKind.Shuttle, 5103, 2, 3, 1, 90),
            new(1, "CONV-01", DeviceKind.Conveyor, 5401, 2, 2, 1),
        };
        var buffers = new List<BufferPosition> { new(1, "BUF-DETOUR", 1, 1, 2, 1) };
        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, [], buffers);

        var blockedPath = new HashSet<GridCoord>
        {
            new(1, 2, 1),
            new(1, 2, 2),
            new(1, 2, 3),
            new(1, 2, 4),
        };

        var selected = StandbyAndYieldEvaluator.SelectSafeYieldCoord(
            topology,
            new RoutePlanner(),
            blockerCoord: new GridCoord(1, 2, 2),
            blockedShuttleCoord: new GridCoord(1, 2, 1),
            blockedTaskTarget: new GridCoord(1, 2, 4),
            blockedTaskIsLoaded: false,
            blockedTaskPathCells: blockedPath,
            occupiedCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1), new(1, 2, 3) },
            physicalCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1), new(1, 2, 3) },
            physicalCellsByOthersOfBlockedShuttle: new HashSet<GridCoord> { new(1, 2, 2), new(1, 2, 3) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyors: new HashSet<GridCoord> { new(1, 2, 2) },
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 2, 1), new(1, 2, 3) },
            blockedCargoCells: EmptyCoords);

        Assert.Equal(new GridCoord(1, 3, 2), selected);
    }

    [Fact]
    public void SelectSafeYieldCoord_TwoHoistsSharingWaitingCell_DoesNotMaskCorridorIsolation()
    {
        // LIFT-01 (4,1) 与 LIFT-02 (5,2) 共享同一外侧等候格 (4,2)，
        // (4,2) 另连通一处无外部锚点的已预约过道盲格 (4,3)，仅经瓶颈格 (3,2) 连通主过道。
        // 停靠 (3,2) 后自由可达格剩 {(4,2),(4,3)}（2 格，不触发硬底线 2），
        // 绝不能因共享等候格 (4,2) 误将另一台提升机计为外部可达锚点而绕过硬底线 1，应返回 null。
        var warehouse = new Warehouse("双提升机共享等候格保护仓", 5, 4, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Location, GridDirection.None),
            new(1, 1, 1, 2, GridCellKind.Location, GridDirection.None),
            new(1, 1, 1, 3, GridCellKind.Location, GridDirection.None),
            new(1, 1, 1, 4, GridCellKind.Location, GridDirection.None),

            new(1, 1, 2, 1, GridCellKind.Aisle, GridDirection.East),
            new(1, 1, 2, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South),
            new(1, 1, 2, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(1, 1, 2, 4, GridCellKind.Location, GridDirection.West),

            new(1, 1, 3, 1, GridCellKind.Location, GridDirection.None),
            new(1, 1, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.South),
            new(1, 1, 3, 3, GridCellKind.Location, GridDirection.None),
            new(1, 1, 3, 4, GridCellKind.Location, GridDirection.None),

            new(1, 1, 4, 1, GridCellKind.HoistAccess, GridDirection.East),
            new(1, 1, 4, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.West | GridDirection.East | GridDirection.South),
            new(1, 1, 4, 3, GridCellKind.Aisle, GridDirection.West),
            new(1, 1, 4, 4, GridCellKind.Location, GridDirection.None),

            new(1, 1, 5, 1, GridCellKind.Location, GridDirection.None),
            new(1, 1, 5, 2, GridCellKind.HoistAccess, GridDirection.North),
            new(1, 1, 5, 3, GridCellKind.Location, GridDirection.None),
            new(1, 1, 5, 4, GridCellKind.Location, GridDirection.None),
        };
        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 90),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 2, 1, 90),
            new(1, "LIFT-01", DeviceKind.Lift, 5301, 4, 1, 1),
            new(1, "LIFT-02", DeviceKind.Lift, 5302, 5, 2, 1),
        };
        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, [], []);

        var blockedPath = new HashSet<GridCoord>
        {
            new(1, 2, 1),
            new(1, 2, 2),
            new(1, 2, 3),
            new(1, 2, 4),
        };

        var selected = StandbyAndYieldEvaluator.SelectSafeYieldCoord(
            topology,
            new RoutePlanner(),
            blockerCoord: new GridCoord(1, 2, 2),
            blockedShuttleCoord: new GridCoord(1, 2, 1),
            blockedTaskTarget: new GridCoord(1, 2, 4),
            blockedTaskIsLoaded: false,
            blockedTaskPathCells: blockedPath,
            occupiedCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1), new(1, 4, 3) },
            physicalCellsByOthersOfBlocker: new HashSet<GridCoord> { new(1, 2, 1) },
            physicalCellsByOthersOfBlockedShuttle: new HashSet<GridCoord> { new(1, 2, 2) },
            occupiedChargingStationsByOthers: EmptyCoords,
            occupiedConveyors: EmptyCoords,
            otherShuttlesOnSameLayer: new HashSet<GridCoord> { new(1, 2, 1) },
            blockedCargoCells: EmptyCoords);

        Assert.Null(selected);
    }
}
