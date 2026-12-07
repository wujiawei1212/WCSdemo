# 穿梭车跨层充电、安全离桩与改道失败上限修复实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 修复三个实测缺陷——（1）同层无可用充电桩时自动跨层选择其他层空闲可达充电桩；（2）穿梭车充满离桩选格时基于连通性 BFS 校验，避免停靠格堵死充电桩进桩路线；（3）让前端配置的「改道失败上限（`SimulationSetting.RerouteLimit`，0=不限）」精确生效并防止失败的自动充电/离桩任务无限重刷。

**Architecture:** 全部修复限定在 `WcsDemo.Wcs` 调度引擎、路径/拓扑评估层及 `WcsDemoWebApi/appsettings.json` 配置默认值，零数据库表结构变更与零 EF Core 迁移。跨层选桩复用现有 `HoistScheduler.SelectBestHoist` 与 `TransferTaskOrchestrator.BuildShuttleReachStages` 跨层能力；离桩防堵桩抽象为独立无状态评估器 `ChargingStandbyEvaluator`；改道失败上限通过默认开启 `WcsOptions.FailTaskWhenRerouteLimitExceeded`、在 `TaskExecutionContext` 中分离 `RerouteFailureCount` 与 `RerouteCount`、修正 `rerouteLimit > 0 && RerouteFailureCount >= rerouteLimit` 判定及自动充电失败抑制闭环完成。

**Tech Stack:** .NET 10 / C# / ASP.NET Core / xUnit / EF Core InMemory（单测）

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md` 及用户实测缺陷反馈（2026年12月07日）

## Global Constraints

- 文档与代码注释使用中文，日期格式 `YYYY年MM月DD日`。
- 严守依赖方向：`WcsDemo.Domain` / `WcsDemo.Contracts` 零外部依赖；本次不新增数据库字段与 EF Core 迁移。
- 同层普通移动严禁借道 `HoistAccess` 井道格（`allowHoistAccess: false`）。
- 跨层充电任务仍严格遵守阶段 10.5「提升机先占后走、出梯释放」与阶段 9「同层多充电桩精确坐标 `ChargingStation(layer,row,col)` 预约」语义。
- Windows PowerShell 5.1 下串行命令不使用 `&&`；沙箱内构建附带 `-p:UseSharedCompilation=false -m:1`；`dotnet test` 按需使用 `BypassSandbox: true`。

## File Structure

- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Topology/WcsGridTopology.cs` — 新增 `GetAllChargingStations()` 与 `GetCellsOnLayer(int layer)`，为跨层选桩与本层连通性评估提供只读拓扑视图。
- Create: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/ChargingStandbyEvaluator.cs` — 独立无状态离桩待命格安全评估器，校验「从充电桩到候选格可达」与「停在候选格不使本层充电桩不可达（硬底线 + 三级偏好）」。
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs` — 注入 `RoutePlanner` 与 `HoistScheduler`；升级 `SelectAvailableChargingStation` 支持同层优先 → 跨层空闲可达充电桩；升级 `SelectAvailableStandbyCoord` 接入 `ChargingStandbyEvaluator`。
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/WcsOptions.cs` — 将 `FailTaskWhenRerouteLimitExceeded` 默认值改为 `true`。
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/appsettings.json` — 将 `Wcs:FailTaskWhenRerouteLimitExceeded` 改为 `true`。
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs` — 在 `TaskExecutionContext` 新增 `RerouteFailureCount` 属性。
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs` — 修正改道失败计数与 `rerouteLimit`（`0=不限`、`>= rerouteLimit` 失败）判断；修复 `EvaluateBatteryPoliciesAsync` 仅查询活跃 `Queued`/`Executing` 任务；新增 `_suppressedAutoBatteryTasks` 防止自动充电/离桩失败后每 200ms 无限重刷。
- Create: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/ChargingStandbyEvaluatorTests.cs` — 充满离桩防堵桩算法专项单元测试。
- Modify: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TopologyAndStateStoreTests.cs` — 补充 `GetAllChargingStations` 与 `GetCellsOnLayer` 单元测试。
- Modify: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/BatteryChargeSchedulerTests.cs` — 更新构造调用并新增跨层选桩与物理占位过滤单元测试。
- Modify: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/OrchestratorAndBatteryTests.cs` — 更新 `BatteryChargeScheduler` 构造调用。
- Modify: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` — 新增改道失败上限生效、`0=不限`、仅计改道失败不计成功、充电任务超限失败抑制防刷，以及跨层充电+安全离桩端到端联动测试。
- Modify: `WcsDemoSolution/docs/progress.md` & `CLAUDE.md` — 阶段收尾同步记录。

---

### Task 1: 拓扑全层查询补齐与跨层空闲充电桩选择（修复问题 1）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Topology/WcsGridTopology.cs:340-355`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs:28-176`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:2274-2297`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TopologyAndStateStoreTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/BatteryChargeSchedulerTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/OrchestratorAndBatteryTests.cs`

**Interfaces:**
- Produces in `WcsGridTopology`:
  - `public IReadOnlyList<ChargingStation> GetAllChargingStations()`
  - `public IReadOnlyList<GridCell> GetCellsOnLayer(int layer)`
- Produces in `BatteryChargeScheduler`:
  - `public BatteryChargeScheduler(DeviceStateStore stateStore, SpaceReservationManager reservations, RoutePlanner routePlanner, HoistScheduler hoistScheduler)`
  - `EvaluateShuttles(...)` 签名保持不变，便于既有调用方零改动复用。

- [ ] **Step 1: 编写失败的单元测试（拓扑全层查询 + 跨层选桩 + 无可用提升机不生成任务 + 物理占位过滤）**

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TopologyAndStateStoreTests.cs` 的 `Build_ResolvesLocationBufferStationAndHoistAccess` 之后补充测试：

```csharp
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
```

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/BatteryChargeSchedulerTests.cs` 中更新 `CreateMultiChargerContext` 传入 `RoutePlanner` 和 `HoistScheduler`，并新增跨层充电场景辅助方法与测试用例（同时更新 `OrchestratorAndBatteryTests.cs:36` 传入 `planner, hoistScheduler`）：

```csharp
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
```

- [ ] **Step 2: 运行定向测试确认编译/断言按预期失败**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~BatteryChargeSchedulerTests|FullyQualifiedName~TopologyAndStateStoreTests"`（`BypassSandbox: true`）
Expected: FAIL（`GetAllChargingStations`、`GetCellsOnLayer` 与新构造函数签名尚未实现）。

- [ ] **Step 3: 实现 `WcsGridTopology` 全层查询、`BatteryChargeScheduler` 跨层选桩与 `WcsEngine` 活跃充电任务精确查询**

1. 在 `WcsDemoSolution/src/WcsDemo.Wcs/Topology/WcsGridTopology.cs` 的 `GetChargingStations(int layer)` 后新增：

```csharp
    public IReadOnlyList<ChargingStation> GetAllChargingStations() =>
        _chargingStationsByLayer
            .OrderBy(kv => kv.Key)
            .SelectMany(kv => kv.Value)
            .ToArray();

    public IReadOnlyList<GridCell> GetCellsOnLayer(int layer) =>
        _cells.Values
            .Where(c => c.Layer == layer)
            .OrderBy(c => c.Row)
            .ThenBy(c => c.Column)
            .ToArray();
```

2. 在 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs` 注入 `RoutePlanner` 与 `HoistScheduler`，并升级 `SelectAvailableChargingStation`：

```csharp
public sealed class BatteryChargeScheduler
{
    private static readonly IReadOnlySet<GridCoord> EmptyCoords = new HashSet<GridCoord>();

    private readonly DeviceStateStore _stateStore;
    private readonly SpaceReservationManager _reservations;
    private readonly RoutePlanner _routePlanner;
    private readonly HoistScheduler _hoistScheduler;

    public BatteryChargeScheduler(
        DeviceStateStore stateStore,
        SpaceReservationManager reservations,
        RoutePlanner routePlanner,
        HoistScheduler hoistScheduler)
    {
        _stateStore = stateStore;
        _reservations = reservations;
        _routePlanner = routePlanner;
        _hoistScheduler = hoistScheduler;
    }
```

升级 `SelectAvailableChargingStation`：

```csharp
    private ChargingStation? SelectAvailableChargingStation(
        WcsGridTopology topology,
        GridCoord shuttlePos,
        string shuttleId,
        IReadOnlySet<GridCoord>? reservedChargeTargetCoords,
        HashSet<GridCoord> claimedStationsThisTick)
    {
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);
        var otherPhysical = _reservations.GetPhysicalCellsByOthers(shuttleId);

        bool IsStationAvailable(ChargingStation station, GridCoord coord) =>
            !_reservations.IsChargingStationOccupiedByOther(coord, shuttleId)
            && (reservedChargeTargetCoords is null || !reservedChargeTargetCoords.Contains(coord))
            && !claimedStationsThisTick.Contains(coord)
            && !otherPhysical.Contains(coord);

        // 1. 同层优先：优先选择当前层无物理阻挡且路径最短的空闲充电桩，其次当前层静态可达且距离最近的空闲充电桩
        ChargingStation? bestSameLayer = null;
        var bestSameLayerConflictPenalty = int.MaxValue;
        var bestSameLayerDistance = int.MaxValue;

        foreach (var station in topology.GetChargingStations(shuttlePos.Layer))
        {
            var coord = new GridCoord(station.Layer, station.Row, station.Column);
            if (!IsStationAvailable(station, coord))
                continue;

            var conflictFreePath = _routePlanner.FindPath(
                topology,
                shuttlePos,
                coord,
                isLoaded: false,
                EmptyCoords,
                occupiedStations,
                otherPhysical,
                preferConflictFree: true,
                allowFallbackOnDynamicBlock: false,
                avoidGoalIfDynamicBlocked: true,
                allowHoistAccess: false);

            var path = conflictFreePath ?? _routePlanner.FindPath(
                topology,
                shuttlePos,
                coord,
                isLoaded: false,
                EmptyCoords,
                occupiedStations,
                dynamicAvoidCells: null,
                preferConflictFree: false,
                allowFallbackOnDynamicBlock: true,
                avoidGoalIfDynamicBlocked: false,
                allowHoistAccess: false);

            if (path is null)
                continue;

            var conflictPenalty = conflictFreePath is not null ? 0 : 1;
            var distance = path.Count - 1;
            if (bestSameLayer is null
                || conflictPenalty < bestSameLayerConflictPenalty
                || (conflictPenalty == bestSameLayerConflictPenalty && distance < bestSameLayerDistance)
                || (conflictPenalty == bestSameLayerConflictPenalty
                    && distance == bestSameLayerDistance
                    && string.Compare(station.Code, bestSameLayer.Code, StringComparison.Ordinal) < 0))
            {
                bestSameLayer = station;
                bestSameLayerConflictPenalty = conflictPenalty;
                bestSameLayerDistance = distance;
            }
        }

        if (bestSameLayer is not null)
            return bestSameLayer;

        // 2. 同层无可用充电桩时：遍历其他层空闲充电桩，校验经健康提升机跨层可达，按层差最小 -> 综合路由代价最小 -> 编码字典序择优
        ChargingStation? bestCrossLayer = null;
        var bestLayerDiff = int.MaxValue;
        var bestHoistScore = int.MaxValue;

        foreach (var station in topology.GetAllChargingStations())
        {
            if (station.Layer == shuttlePos.Layer)
                continue;

            var coord = new GridCoord(station.Layer, station.Row, station.Column);
            if (!IsStationAvailable(station, coord))
                continue;

            var hoist = _hoistScheduler.SelectBestHoist(
                topology,
                shuttleId,
                shuttlePos,
                shuttlePos.Layer,
                station.Layer,
                isLoaded: false,
                EmptyCoords,
                targetCoord: coord);

            if (hoist is null)
                continue;

            var layerDiff = Math.Abs(station.Layer - shuttlePos.Layer);
            if (bestCrossLayer is null
                || layerDiff < bestLayerDiff
                || (layerDiff == bestLayerDiff && hoist.Score < bestHoistScore)
                || (layerDiff == bestLayerDiff
                    && hoist.Score == bestHoistScore
                    && string.Compare(station.Code, bestCrossLayer.Code, StringComparison.Ordinal) < 0))
            {
                bestCrossLayer = station;
                bestLayerDiff = layerDiff;
                bestHoistScore = hoist.Score;
            }
        }

        return bestCrossLayer;
    }
```

3. 在 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs` 的 `EvaluateBatteryPoliciesAsync`（约第 2278 行）将全表 200 条查询改为仅查询 `Queued` 与 `Executing` 状态，防止历史任务累积后遗漏跨层已预约充电桩：

```csharp
        var queuedTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Queued, null, 200, ct);
        var executingTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Executing, null, 200, ct);
        var queuedAndExec = queuedTasks.Concat(executingTasks).ToList();
```

- [ ] **Step 4: 运行单元测试验证通过**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~BatteryChargeSchedulerTests|FullyQualifiedName~OrchestratorAndBatteryTests|FullyQualifiedName~TopologyAndStateStoreTests"`（`BypassSandbox: true`）
Expected: 全部 PASS。

- [ ] **Step 5: 提交 Task 1 变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Topology/WcsGridTopology.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TopologyAndStateStoreTests.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/BatteryChargeSchedulerTests.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/OrchestratorAndBatteryTests.cs
git commit -m "feat(wcs): support cross-layer free charger selection when current layer is full"
```

---

### Task 2: 充满离桩待命格充电桩可达性评估器与防堵桩选择（修复问题 2）

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/ChargingStandbyEvaluator.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs:175-192`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/ChargingStandbyEvaluatorTests.cs`

**Interfaces:**
- Consumes from Task 1:
  - `WcsGridTopology.GetCellsOnLayer(int layer)`
- Produces:
  - `ChargingStandbyEvaluator.SelectSafeStandbyCoord(WcsGridTopology topology, RoutePlanner routePlanner, GridCoord stationCoord, IReadOnlySet<GridCoord> occupiedCellsByOthers, IReadOnlySet<GridCoord> physicalCellsByOthers, IReadOnlySet<GridCoord> occupiedChargingStationsByOthers, IReadOnlySet<GridCoord> claimedStandbyThisTick, IReadOnlySet<GridCoord> otherShuttlesOnSameLayer) : GridCoord?`

- [ ] **Step 1: 编写失败的单元测试（覆盖单出口瓶颈、多格瓶颈、门口缓冲位改选安全过道、双通道动态合围、同 tick 双车离桩、无安全格返回 null）**

新建 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/ChargingStandbyEvaluatorTests.cs`：

```csharp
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
        reservations.RegisterPhysicalCell("SHUTTLE-02", new GridCoord(1, 1, 5));
        reservations.RegisterPhysicalCell("SHUTTLE-03", new GridCoord(1, 1, 3));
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
```

- [ ] **Step 2: 运行测试确认编译失败（`ChargingStandbyEvaluator` 尚未存在）**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~ChargingStandbyEvaluatorTests"`（`BypassSandbox: true`）
Expected: FAIL（`ChargingStandbyEvaluator` 类型未定义）。

- [ ] **Step 3: 实现 `ChargingStandbyEvaluator` 并接入 `BatteryChargeScheduler.SelectAvailableStandbyCoord`**

新建 `WcsDemoSolution/src/WcsDemo.Wcs/Routing/ChargingStandbyEvaluator.cs`：

```csharp
using WcsDemo.Domain.Layout;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>
/// 穿梭车充满离桩待命格安全评估器：
/// 在选择离桩目标格（Buffer / Aisle）时，校验从充电桩到目标格自身可达，
/// 并模拟穿梭车停靠于该格后是否会使本层充电桩对外部锚点（提升机、其他同层穿梭车、输送线、库位）不可达。
/// </summary>
public static class ChargingStandbyEvaluator
{
    private static readonly IReadOnlySet<GridCoord> EmptyCoords = new HashSet<GridCoord>();

    private sealed record StationReachability(
        int ReachableHoistCount,
        int ReachableOtherShuttleCount,
        int ReachableConveyorCount,
        int ReachableLocationCount,
        int ReachableFreeCellCount);

    public static GridCoord? SelectSafeStandbyCoord(
        WcsGridTopology topology,
        RoutePlanner routePlanner,
        GridCoord stationCoord,
        IReadOnlySet<GridCoord> occupiedCellsByOthers,
        IReadOnlySet<GridCoord> physicalCellsByOthers,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlySet<GridCoord> claimedStandbyThisTick,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(routePlanner);

        var layer = stationCoord.Layer;
        var candidates = topology.FindStandbyCells(layer, stationCoord);
        if (candidates.Count == 0)
            return null;

        var layerCells = topology.GetCellsOnLayer(layer);
        var locationCoords = layerCells
            .Where(c => c.Kind == GridCellKind.Location)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column))
            .ToHashSet();

        var conveyorCoords = topology.GetConveyors()
            .Where(c => c.Layer == layer)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column))
            .ToHashSet();

        var hoistWaitingGroups = new List<IReadOnlyList<GridCoord>>();
        var soleHoistWaitingCells = new HashSet<GridCoord>();
        foreach (var hoistId in topology.GetHoistIds())
        {
            var waiting = topology.GetHoistWaitingCells(hoistId, layer);
            if (waiting.Count == 0)
                continue;

            hoistWaitingGroups.Add(waiting);
            if (waiting.Count == 1)
                soleHoistWaitingCells.Add(waiting[0]);
        }

        // 本层需保护的充电桩集合：必含当前离桩充电桩，以及本层其他充电桩
        var stationsToProtect = topology.GetChargingStations(layer)
            .Select(s => new GridCoord(s.Layer, s.Row, s.Column))
            .Distinct()
            .ToList();
        if (!stationsToProtect.Contains(stationCoord))
            stationsToProtect.Insert(0, stationCoord);

        var reachDynamicAvoid = new HashSet<GridCoord>(physicalCellsByOthers);
        reachDynamicAvoid.UnionWith(claimedStandbyThisTick);

        // 预计算放上候选格之前的各充电桩可达基准（基于当前已有他车物理占位与已申领待命格）
        var baselineByStation = new Dictionary<GridCoord, StationReachability>(stationsToProtect.Count);
        foreach (var s in stationsToProtect)
        {
            var preBlocked = BuildBlockedSet(
                s,
                candidate: null,
                physicalCellsByOthers,
                claimedStandbyThisTick,
                occupiedChargingStationsByOthers);
            baselineByStation[s] = EvaluateStationReachability(
                topology,
                s,
                preBlocked,
                hoistWaitingGroups,
                otherShuttlesOnSameLayer,
                conveyorCoords,
                locationCoords);
        }

        GridCoord? bestCoord = null;
        var bestTier = int.MaxValue;
        var bestKindRank = int.MaxValue; // 0 = Buffer, 1 = Aisle
        var bestDistance = int.MaxValue;

        foreach (var candidate in candidates)
        {
            if (candidate == stationCoord)
                continue;
            if (occupiedCellsByOthers.Contains(candidate) || claimedStandbyThisTick.Contains(candidate))
                continue;

            // 1. 从充电桩到候选待命格当前必须空载无物理阻挡可达
            var path = routePlanner.FindPath(
                topology,
                stationCoord,
                candidate,
                isLoaded: false,
                EmptyCoords,
                occupiedChargingStationsByOthers,
                reachDynamicAvoid,
                preferConflictFree: true,
                allowFallbackOnDynamicBlock: false,
                avoidGoalIfDynamicBlocked: true,
                allowHoistAccess: false);
            if (path is null || path.Count < 2)
                continue;

            // 2. 模拟本车停靠 candidate 后，评估本层各充电桩的可达性退化程度
            var tier = EvaluateCandidateTier(
                topology,
                stationCoord,
                candidate,
                stationsToProtect,
                baselineByStation,
                physicalCellsByOthers,
                claimedStandbyThisTick,
                occupiedChargingStationsByOthers,
                hoistWaitingGroups,
                soleHoistWaitingCells,
                otherShuttlesOnSameLayer,
                conveyorCoords,
                locationCoords);

            if (!tier.HasValue)
                continue;

            var kindRank = topology.TryGetCell(candidate, out var cell) && cell.Kind == GridCellKind.Buffer ? 0 : 1;
            var distance = path.Count - 1;

            if (bestCoord is null
                || tier.Value < bestTier
                || (tier.Value == bestTier && kindRank < bestKindRank)
                || (tier.Value == bestTier && kindRank == bestKindRank && distance < bestDistance)
                || (tier.Value == bestTier
                    && kindRank == bestKindRank
                    && distance == bestDistance
                    && (candidate.Row < bestCoord.Value.Row
                        || (candidate.Row == bestCoord.Value.Row && candidate.Column < bestCoord.Value.Column))))
            {
                bestCoord = candidate;
                bestTier = tier.Value;
                bestKindRank = kindRank;
                bestDistance = distance;
            }
        }

        return bestCoord;
    }

    private static int? EvaluateCandidateTier(
        WcsGridTopology topology,
        GridCoord currentStation,
        GridCoord candidate,
        IReadOnlyList<GridCoord> stationsToProtect,
        IReadOnlyDictionary<GridCoord, StationReachability> baselineByStation,
        IReadOnlySet<GridCoord> physicalCellsByOthers,
        IReadOnlySet<GridCoord> claimedStandbyThisTick,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
        IReadOnlyList<IReadOnlyList<GridCoord>> hoistWaitingGroups,
        IReadOnlySet<GridCoord> soleHoistWaitingCells,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer,
        IReadOnlySet<GridCoord> conveyorCoords,
        IReadOnlySet<GridCoord> locationCoords)
    {
        var allIdeal = !soleHoistWaitingCells.Contains(candidate);
        var allPrimaryPreserved = !soleHoistWaitingCells.Contains(candidate);

        foreach (var station in stationsToProtect)
        {
            var before = baselineByStation[station];
            var blocked = BuildBlockedSet(
                station,
                candidate,
                physicalCellsByOthers,
                claimedStandbyThisTick,
                occupiedChargingStationsByOthers);

            var after = EvaluateStationReachability(
                topology,
                station,
                blocked,
                hoistWaitingGroups,
                otherShuttlesOnSameLayer,
                conveyorCoords,
                locationCoords);

            var hadAnyExternalAnchor = before.ReachableHoistCount > 0
                || before.ReachableOtherShuttleCount > 0
                || before.ReachableConveyorCount > 0
                || before.ReachableLocationCount > 0;

            var hasAnyExternalAnchorAfter = after.ReachableHoistCount > 0
                || after.ReachableOtherShuttleCount > 0
                || after.ReachableConveyorCount > 0
                || after.ReachableLocationCount > 0;

            // 硬底线：不得令原本对外可达的充电桩被封死成孤岛
            if (hadAnyExternalAnchor && !hasAnyExternalAnchorAfter)
                return null;

            // 针对当前离桩充电桩的更强硬底线：原本有提升机或同层其他穿梭车可达时，绝不可全部截断
            if (station == currentStation)
            {
                if (before.ReachableHoistCount > 0 && after.ReachableHoistCount == 0)
                    return null;
                if (before.ReachableOtherShuttleCount > 0 && after.ReachableOtherShuttleCount == 0)
                    return null;
            }

            // 极端空图兜底（无任何库位/提升机/输送线/其他车）：原本有 >= 3 个自由格（除桩与候选外还有余格），不得封死桩出口
            if (!hadAnyExternalAnchor && before.ReachableFreeCellCount >= 3 && after.ReachableFreeCellCount <= 1)
                return null;

            var preservesAllPrimary = after.ReachableHoistCount >= before.ReachableHoistCount
                && after.ReachableOtherShuttleCount >= before.ReachableOtherShuttleCount
                && after.ReachableConveyorCount >= before.ReachableConveyorCount
                && (before.ReachableLocationCount == 0 || after.ReachableLocationCount > 0);

            var preservesAllLocations = after.ReachableLocationCount >= before.ReachableLocationCount;

            if (!preservesAllPrimary)
                allPrimaryPreserved = false;
            if (!preservesAllPrimary || !preservesAllLocations)
                allIdeal = false;
        }

        if (allIdeal)
            return 0;
        if (allPrimaryPreserved)
            return 1;
        return 2;
    }

    private static HashSet<GridCoord> BuildBlockedSet(
        GridCoord station,
        GridCoord? candidate,
        IReadOnlySet<GridCoord> physicalCellsByOthers,
        IReadOnlySet<GridCoord> claimedStandbyThisTick,
        IReadOnlySet<GridCoord> occupiedChargingStationsByOthers)
    {
        var blocked = new HashSet<GridCoord>(physicalCellsByOthers);
        blocked.UnionWith(claimedStandbyThisTick);
        blocked.UnionWith(occupiedChargingStationsByOthers);
        if (candidate.HasValue)
            blocked.Add(candidate.Value);
        // 充电桩自身作为 BFS 起点不视为阻挡
        blocked.Remove(station);
        return blocked;
    }

    private static StationReachability EvaluateStationReachability(
        WcsGridTopology topology,
        GridCoord station,
        IReadOnlySet<GridCoord> blocked,
        IReadOnlyList<IReadOnlyList<GridCoord>> hoistWaitingGroups,
        IReadOnlySet<GridCoord> otherShuttlesOnSameLayer,
        IReadOnlySet<GridCoord> conveyorCoords,
        IReadOnlySet<GridCoord> locationCoords)
    {
        var freeReachable = new HashSet<GridCoord> { station };
        var adjacentToReachable = new HashSet<GridCoord>();
        var queue = new Queue<GridCoord>();
        queue.Enqueue(station);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in topology.GetNeighbors(current))
            {
                if (topology.IsHoistAccess(next))
                    continue;

                if (blocked.Contains(next))
                {
                    adjacentToReachable.Add(next);
                    continue;
                }

                if (freeReachable.Add(next))
                    queue.Enqueue(next);
            }
        }

        var reachableHoists = 0;
        foreach (var waitingGroup in hoistWaitingGroups)
        {
            if (waitingGroup.Any(w => freeReachable.Contains(w)))
                reachableHoists++;
        }

        var reachableOtherShuttles = 0;
        foreach (var otherShuttlePos in otherShuttlesOnSameLayer)
        {
            if (otherShuttlePos == station)
                continue;
            if (freeReachable.Contains(otherShuttlePos) || adjacentToReachable.Contains(otherShuttlePos))
                reachableOtherShuttles++;
        }

        var reachableConveyors = 0;
        foreach (var conv in conveyorCoords)
        {
            if (freeReachable.Contains(conv) || adjacentToReachable.Contains(conv))
                reachableConveyors++;
        }

        var reachableLocations = 0;
        foreach (var loc in locationCoords)
        {
            if (freeReachable.Contains(loc))
                reachableLocations++;
        }

        return new StationReachability(
            reachableHoists,
            reachableOtherShuttles,
            reachableConveyors,
            reachableLocations,
            freeReachable.Count);
    }
}
```

在 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs` 中更新 `SelectAvailableStandbyCoord` 调用 `ChargingStandbyEvaluator.SelectSafeStandbyCoord`：

```csharp
    private GridCoord? SelectAvailableStandbyCoord(
        WcsGridTopology topology,
        GridCoord fromCoord,
        string shuttleId,
        HashSet<GridCoord> claimedStandbyThisTick)
    {
        var occupiedByOthers = _reservations.GetOccupiedCellsByOthers(shuttleId);
        var physicalByOthers = _reservations.GetPhysicalCellsByOthers(shuttleId);
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);

        var otherShuttlesOnSameLayer = new HashSet<GridCoord>();
        foreach (var other in topology.GetShuttles())
        {
            if (string.Equals(other.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
                continue;

            var otherState = _stateStore.TryGet(other.DeviceId);
            if (otherState is { IsConnected: true, HasReported: true, InHoist: false, Position: GridCoord otherPos }
                && otherPos.Layer == fromCoord.Layer
                && otherState.State is not (DeviceRunState.Fault or DeviceRunState.Offline)
                && !topology.IsChargingStation(otherPos))
            {
                otherShuttlesOnSameLayer.Add(otherPos);
            }
        }

        return ChargingStandbyEvaluator.SelectSafeStandbyCoord(
            topology,
            _routePlanner,
            fromCoord,
            occupiedByOthers,
            physicalByOthers,
            occupiedStations,
            claimedStandbyThisTick,
            otherShuttlesOnSameLayer);
    }
```

- [ ] **Step 4: 运行单元测试验证通过（含既有 `BatteryChargeSchedulerTests` 与 `OrchestratorAndBatteryTests` 零回退）**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~ChargingStandbyEvaluatorTests|FullyQualifiedName~BatteryChargeSchedulerTests|FullyQualifiedName~OrchestratorAndBatteryTests"`（`BypassSandbox: true`）
Expected: 全部 PASS。

- [ ] **Step 5: 提交 Task 2 变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Routing/ChargingStandbyEvaluator.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/ChargingStandbyEvaluatorTests.cs
git commit -m "fix(wcs): prevent leave-charger standby cell from blocking charger reachability"
```

---

### Task 3: 改道失败上限生效、精准计数语义与自动充电失败防刷保护（修复问题 3）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/WcsOptions.cs:28-31`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/appsettings.json:50-54`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs:186-195`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:66-74,378-385,2040-2082,2236-2258,2298-2355,2451-2462,2567-2580,2920-2936`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`

**Interfaces:**
- Produces in `WcsOptions`:
  - `public bool FailTaskWhenRerouteLimitExceeded { get; set; } = true;`
- Produces in `TaskExecutionContext`:
  - `public int RerouteFailureCount { get; set; }`

- [ ] **Step 1: 编写失败的单元测试（改道失败恰好达到上限 2 次失败、上限 0 不限、成功改道不计入失败上限、充电失败抑制防刷与重发/复位恢复）**

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` 末尾新增 4 个单元测试：

```csharp
    [Fact]
    public async Task RerouteFailureLimit_FailsTaskExactlyOnConfiguredLimit()
    {
        var dbName = $"wcs-rr-limit-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1, 2, 1.5, 4, 0.2, 0.5, 0.5, 90, 5, 0, 0,
                    WaitTimeoutSeconds: 60, RerouteLimit: 2, AutoConfirmOutboundPickup: true),
                "test");

            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // SHUTTLE-01 从 (2,1,1) 去 (1,3,1) 充电桩，将 (1,2,1) 与 (2,3,1) 两个进入口全部用其他车物理堵死，确保改道必失败
            var task = new TransferTask("TSK-RRL-2", TransferTaskType.Charge, 95, "R2-C01-L01", "CHG-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        // 堵死通往 (1,3,1) 的唯一两条非井道入口：(1,2,1) 与 (2,3,1)
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-2", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("rr-limit-start");

        // 等待首次冲突进入等待
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.WaitingEvents.Any(e => e.TaskId == taskId))
            await Task.Delay(20);
        Assert.Contains(notifier.WaitingEvents, e => e.TaskId == taskId);

        // 第 1 次等待超时 -> 改道失败第 1 次（1 < 2，不得判任务失败）
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("rr-limit-fail-1");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count < 1)
            await Task.Delay(20);

        Assert.Single(notifier.ReroutedEvents);
        Assert.False(notifier.ReroutedEvents[0].Succeeded);
        Assert.Empty(notifier.FailedEvents);

        // 第 2 次等待超时 -> 改道失败第 2 次（2 >= 2，立刻标记任务失败 REROUTE_LIMIT_EXCEEDED，不再继续重试）
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("rr-limit-fail-2");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskId == taskId))
            await Task.Delay(20);

        Assert.Equal(2, notifier.ReroutedEvents.Count);
        var failed = Assert.Single(notifier.FailedEvents, e => e.TaskId == taskId);
        Assert.Equal("REROUTE_LIMIT_EXCEEDED", failed.ErrorCode);

        // 即使再推进一个周期，也不会产生第 3 次改道，也不会自动刷出新的 CHG 任务
        time.Advance(TimeSpan.FromSeconds(65));
        fake.PostWakeup("rr-limit-after-fail");
        await Task.Delay(80);
        Assert.Equal(2, notifier.ReroutedEvents.Count);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var allChargeTasks = (await tasks.ListAllAsync()).Where(t => t.Type == TransferTaskType.Charge).ToList();
            var onlyTask = Assert.Single(allChargeTasks);
            Assert.Equal(TransferTaskStatus.Failed, onlyTask.Status);
            Assert.Equal("REROUTE_LIMIT_EXCEEDED", onlyTask.ErrorCode);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RerouteFailureLimitZero_MeansUnlimitedAndDoesNotFailTask()
    {
        var dbName = $"wcs-rr-zero-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1, 2, 1.5, 4, 0.2, 0.5, 0.5, 90, 5, 0, 0,
                    WaitTimeoutSeconds: 60, RerouteLimit: 0, AutoConfirmOutboundPickup: true),
                "test");

            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-RRL-0", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R1-C03-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-2", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("rr-zero-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.WaitingEvents.Any(e => e.TaskId == taskId))
            await Task.Delay(20);

        // 连续 3 次改道失败，因 RerouteLimit = 0（不限），任务不得自动失败
        for (var i = 1; i <= 3; i++)
        {
            time.Advance(TimeSpan.FromSeconds(61));
            fake.PostWakeup($"rr-zero-fail-{i}");
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count < i)
                await Task.Delay(20);
        }

        Assert.Equal(3, notifier.ReroutedEvents.Count);
        Assert.All(notifier.ReroutedEvents, e => Assert.False(e.Succeeded));
        Assert.Empty(notifier.FailedEvents);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RerouteFailureLimit_CountsOnlyFailedReroutesNotSuccessfulOnes()
    {
        var dbName = $"wcs-rr-failonly-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1, 2, 1.5, 4, 0.2, 0.5, 0.5, 90, 5, 0, 0,
                    WaitTimeoutSeconds: 60, RerouteLimit: 2, AutoConfirmOutboundPickup: true),
                "test");

            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-RRL-MIX", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R1-C03-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        // 预设一个正在执行的上下文：已经有 2 次成功改道（RerouteCount = 2），但 RerouteFailureCount = 0
        var ctx = new TaskExecutionContext(
            taskId, "TSK-RRL-MIX", TransferTaskType.LeaveCharger, "SHUTTLE-01",
            [new ShuttleMoveStage("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 3), IsLoaded: false)])
        {
            RerouteCount = 2,
            RerouteFailureCount = 0,
        };
        engine.RegisterActiveTaskForTest(ctx);

        using (var startScope = sp.CreateScope())
        {
            var tasks = startScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = startScope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var t = (await tasks.GetByIdAsync(taskId))!;
            t.Start();
            t.RecordReroute();
            t.RecordReroute();
            await db.SaveChangesAsync();
        }

        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-2", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("rr-mix-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.WaitingEvents.Any(e => e.TaskId == taskId))
            await Task.Delay(20);

        // 第 1 次改道失败：虽然 RerouteCount 已达 3，但 RerouteFailureCount = 1 < 2，绝不误判超限失败
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("rr-mix-fail-1");
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count < 1)
            await Task.Delay(20);
        Assert.Empty(notifier.FailedEvents);

        // 第 2 次改道失败：RerouteFailureCount = 2 >= 2，此时才判失败
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("rr-mix-fail-2");
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskId == taskId))
            await Task.Delay(20);
        Assert.Contains(notifier.FailedEvents, e => e.TaskId == taskId && e.ErrorCode == "REROUTE_LIMIT_EXCEEDED");

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ChargeTaskFailedByRerouteLimit_ResumesAutoChargeAfterResetDevice()
    {
        var dbName = $"wcs-chg-suppress-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1, 2, 1.5, 4, 0.2, 0.5, 0.5, 90, 5, 0, 0,
                    WaitTimeoutSeconds: 60, RerouteLimit: 1, AutoConfirmOutboundPickup: true),
                "test");
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        // 2 层充电桩已被他车占用，1 层充电桩门口 (1,2,1) 与 (2,3,1) 被物理堵死，SHUTTLE-01 低电量自动建 1 层充电任务
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-L2", null, new WcsDemo.Wcs.Topology.GridCoord(2, 1, 3), out _));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-2", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("chg-suppress-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);

        // 第 1 次超时即达 RerouteLimit = 1 -> 充电任务失败
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("chg-suppress-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.FailedEvents.Count == 0)
            await Task.Delay(20);
        Assert.Contains(notifier.FailedEvents, e => e.ErrorCode == "REROUTE_LIMIT_EXCEEDED");

        // 额外等待数个调度 tick，确认不会重复刷出第 2 个自动充电任务
        await Task.Delay(100);
        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Single(await tasks.ListAllAsync(), t => t.Type == TransferTaskType.Charge);
        }

        // 清障并复位 SHUTTLE-02 后解除抑制，SHUTTLE-01 重新低电量时恢复自动生成新充电任务
        reservations.ReleasePhysicalCell("SHUTTLE-BLK-1");
        reservations.ReleasePhysicalCell("SHUTTLE-BLK-2");
        Assert.True(await engine.ResetDeviceAsync("SHUTTLE-02"));
        fake.PostWakeup("chg-suppress-after-reset");

        deadline = DateTime.UtcNow.AddSeconds(5);
        var chargeTaskCount = 0;
        while (DateTime.UtcNow < deadline)
        {
            using var checkScope = sp.CreateScope();
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            chargeTaskCount = (await tasks.ListAllAsync()).Count(t => t.Type == TransferTaskType.Charge);
            if (chargeTaskCount >= 2)
                break;
            await Task.Delay(20);
        }
        Assert.Equal(2, chargeTaskCount);

        await engine.StopAsync(CancellationToken.None);
    }
```

- [ ] **Step 2: 运行测试确认按预期失败**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~RerouteFailureLimit|FullyQualifiedName~ChargeTaskFailedByRerouteLimit"`（`BypassSandbox: true`）
Expected: FAIL（`FailTaskWhenRerouteLimitExceeded` 默认 `false`、`RerouteFailureCount` 未定义、`rerouteLimit == 0` 未豁免、失败充电无抑制）。

- [ ] **Step 3: 实施最小精确修复**

1. `WcsDemoSolution/src/WcsDemo.Wcs/WcsOptions.cs`：

```csharp
    /// <summary>改道失败次数达到上限（SimulationSetting.RerouteLimit > 0）后是否自动将任务标记为失败（默认启用）。</summary>
    public bool FailTaskWhenRerouteLimitExceeded { get; set; } = true;
```

2. `WcsDemoSolution/src/WcsDemoWebApi/appsettings.json`：

```json
    "FailTaskWhenRerouteLimitExceeded": true
```

3. `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs`：在 `TaskExecutionContext` 的 `public int RerouteCount { get; set; }` 后新增：

```csharp
    /// <summary>本次任务执行周期内改道失败次数（不含改道成功与切梯成功）。</summary>
    public int RerouteFailureCount { get; set; }
```

4. `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`：
   - 字段区新增：
     ```csharp
     private readonly HashSet<(string DeviceId, TransferTaskType Type)> _suppressedAutoBatteryTasks = new();
     ```
   - `TryLoadOrReloadTopologyAsync` 清空 `_suppressedAutoBatteryTasks.Clear();`。
   - `TryHandleMoveWaitTimeoutAsync` 更新失败计数、文案与上限判断：
     ```csharp
        ctx.RerouteCount++;
        if (!rerouteSucceeded)
            ctx.RerouteFailureCount++;

        var detail = rerouteSucceeded
            ? (usedTier2
                ? $"等待超时 {waitTimeoutSeconds}s 二级避障改道成功：{string.Join(" -> ", newPath!)}"
                : $"等待超时 {waitTimeoutSeconds}s 改道成功：{string.Join(" -> ", newPath!)}")
            : (rerouteLimit > 0
                ? $"等待超时 {waitTimeoutSeconds}s 改道失败（第 {ctx.RerouteFailureCount}/{rerouteLimit} 次）：无可用无冲突替代路径"
                : $"等待超时 {waitTimeoutSeconds}s 改道失败（第 {ctx.RerouteFailureCount} 次，不限上限）：无可用无冲突替代路径");

        using (var scope = _scopeFactory.CreateScope())
        {
            var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var eventRepo = scope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var task = await taskRepo.GetByIdAsync(ctx.TaskId, ct);
            if (task is not null)
            {
                task.RecordReroute();
                await eventRepo.AddAsync(new TaskEvent(task.Id, TaskEventType.Reroute, detail), ct);
                await uow.SaveChangesAsync(ct);
            }
        }

        await _notifier.NotifyTaskReroutedAsync(new TaskReroutedEvent(
            ctx.TaskId, ctx.TaskNo, move.ShuttleId, ctx.RerouteCount, rerouteSucceeded, detail, now.UtcDateTime), ct);

        if (rerouteSucceeded)
        {
            ctx.ActiveMoveSession = new MoveSession(move.ShuttleId, move.Target, move.IsLoaded, newPath!);
            ClearWaiting(ctx);
            return MoveTimeoutOutcome.ResumedOrRerouted;
        }

        if (_options.FailTaskWhenRerouteLimitExceeded
            && rerouteLimit > 0
            && ctx.RerouteFailureCount >= rerouteLimit)
        {
            await FailStepAndTaskAsync(ctx, "REROUTE_LIMIT_EXCEEDED", detail, ct);
            return MoveTimeoutOutcome.NotHandled;
        }
     ```
   - `FailStepAndTaskAsync` 与 `MarkTaskFailedDirectAsync` 中，若任务类型为 `TransferTaskType.Charge` 或 `TransferTaskType.LeaveCharger`，调用辅助方法 `SuppressAutoBatteryTask(shuttleId, taskType)` 记录抑制并输出告警日志。
   - `DispatchQueuedTasksAsync` 中任务启动成功后：
     - 若为 `Charge` / `LeaveCharger`，清除 `(shuttleId.ToUpperInvariant(), task.Type)`；
     - 否则清除该车全部自动充电/离桩抑制。
   - `ProcessResetDeviceRequestsAsync` 完成复位后，调用 `_suppressedAutoBatteryTasks.Clear();`。
   - `EvaluateBatteryPoliciesAsync` 中：
     - 在生成动作前先按当前设备实报状态清理不再满足触发条件的抑制项（电量已 `>= policy.LowBatteryThreshold` 或已在充电桩则解除 `Charge` 抑制；已不在充电桩或不再 `FullyCharged` 则解除 `LeaveCharger` 抑制）；
     - 过滤掉命中 `_suppressedAutoBatteryTasks` 的 `CreateChargeTaskAction` 与 `CreateLeaveChargerTaskAction`。

- [ ] **Step 4: 运行定向测试与全部 `WcsEngineTests` 验证通过**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj`（`BypassSandbox: true`）
Expected: 全部 PASS，0 失败。

- [ ] **Step 5: 提交 Task 3 变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/WcsOptions.cs WcsDemoSolution/src/WcsDemoWebApi/appsettings.json WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs
git commit -m "fix(wcs): enforce reroute failure limit and suppress auto-battery recreate loops"
```

---

### Task 4: 跨层充电与安全离桩端到端联动测试、全量回归与文档同步

**Files:**
- Modify: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`
- Modify: `WcsDemoSolution/docs/progress.md`
- Modify: `CLAUDE.md`

**Interfaces:**
- Consumes: Task 1（跨层选桩）、Task 2（`ChargingStandbyEvaluator` 防堵桩离桩）、Task 3（改道失败上限与防刷保护）。

- [ ] **Step 1: 编写跨层充电 + 安全离桩端到端联动集成测试**

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` 末尾新增 `CrossLayerChargingAndSafeLeaveCharger_FullCycleKeepsChargerReachable`：

```csharp
    [Fact]
    public async Task CrossLayerChargingAndSafeLeaveCharger_FullCycleKeepsChargerReachable()
    {
        var dbName = $"wcs-xlayer-chg-leave-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);

        // 构建 2 层 3×4 瓶颈充电桩仓库：每层充电桩在 (3,4) 仅北通 (2,4)（门口设为 Buffer 作为陷阱），安全缓冲位在 (3,2)
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
            var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();

            var warehouse = new Warehouse("跨层充电与安全离桩仓", 3, 4, 2);
            await layouts.AddWarehouseAsync(warehouse);
            await db.SaveChangesAsync();
            var version = new LayoutVersion(warehouse.Id, 1, "{}");
            await layouts.AddVersionAsync(version);
            await db.SaveChangesAsync();
            warehouse.SetCurrentVersion(1);

            var cells = new List<GridCell>();
            var stations = new List<ChargingStation>();
            var buffers = new List<BufferPosition>();
            for (var layer = 1; layer <= 2; layer++)
            {
                cells.Add(new GridCell(version.Id, layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 1, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East));
                cells.Add(new GridCell(version.Id, layer, 1, 4, GridCellKind.Aisle, GridDirection.West | GridDirection.South));

                cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.West | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.None));
                cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Buffer, GridDirection.North | GridDirection.South));

                cells.Add(new GridCell(version.Id, layer, 3, 1, layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle, GridDirection.North | GridDirection.East));
                cells.Add(new GridCell(version.Id, layer, 3, 2, GridCellKind.Buffer, GridDirection.North | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 3, 3, GridCellKind.Location, GridDirection.None));
                cells.Add(new GridCell(version.Id, layer, 3, 4, GridCellKind.ChargingStation, GridDirection.North));

                stations.Add(new ChargingStation(version.Id, $"CHG-L0{layer}", layer, 3, 4));
                buffers.Add(new BufferPosition(version.Id, $"BUF-DOOR-L0{layer}", layer, 2, 4, 1));
                buffers.Add(new BufferPosition(version.Id, $"BUF-SAFE-L0{layer}", layer, 3, 2, 1));

                await locations.AddRangeAsync(
                [
                    new Location($"R2-C01-L0{layer}", 2, 1, layer),
                    new Location($"R2-C02-L0{layer}", 2, 2, layer),
                ]);
            }

            await layouts.AddGridCellsAsync(cells);
            await layouts.AddChargingStationsAsync(stations);
            await layouts.AddBufferPositionsAsync(buffers);
            await layouts.AddDeviceInstancesAsync(
            [
                new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 15),
                new DeviceInstance(version.Id, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 3, 4, 1, 45),
                new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
                new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            ]);
            await policies.AddAsync(new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90));
            await settings.AddAsync(new SimulationSetting(waitTimeoutSeconds: 60, rerouteLimit: 2));
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-02 正在 1 层充电桩充电，SHUTTLE-01 在 1 层低电量 -> 应跨层去 2 层 CHG-L02 充电
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Charging, new Position(3, 4, 1), 45, ChargingState.Charging));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        fake.PostWakeup("xlayer-charge-start");

        // 自动驱动 LIFT-01 与 SHUTTLE-01 完成跨层充电，再上报充满并驱动完成安全离桩
        var handled = 0;
        var shuttle1Pos = new Position(2, 1, 1);
        var shuttle1Battery = 15.0;
        var shuttle1InHoist = false;
        string? shuttle1HoistId = null;
        var reportedFull = false;

        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline
            && notifier.CompletedEvents.All(e => e.TaskType != TransferTaskType.LeaveCharger))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);

                if (devId == "LIFT-01")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Lift, DeviceState.Idle, new Position(1, 1, layer)));
                    if (shuttle1InHoist)
                    {
                        shuttle1Pos = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus(
                            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
                            shuttle1Pos, shuttle1Battery, IsLoaded: false, InHoist: true, HoistId: shuttle1HoistId));
                    }
                }
                else if (devId == "SHUTTLE-01")
                {
                    if (cmd == DeviceCommands.MoveTo)
                    {
                        shuttle1Pos = new Position(
                            json.GetProperty("row").GetInt32(),
                            json.GetProperty("column").GetInt32(),
                            shuttle1Pos.Layer);
                    }
                    else if (cmd == DeviceCommands.EnterHoist)
                    {
                        shuttle1InHoist = true;
                        shuttle1HoistId = json.GetProperty("hoistId").GetString();
                    }
                    else if (cmd == DeviceCommands.ExitHoist)
                    {
                        shuttle1InHoist = false;
                        shuttle1HoistId = null;
                        shuttle1Pos = new Position(
                            json.GetProperty("row").GetInt32(),
                            json.GetProperty("column").GetInt32(),
                            shuttle1Pos.Layer);
                    }

                    fake.PushStatus(new DeviceStatus(
                        devId, DeviceType.Shuttle, DeviceState.Idle,
                        shuttle1Pos, shuttle1Battery, ChargingState.NotCharging,
                        IsLoaded: false, InHoist: shuttle1InHoist, HoistId: shuttle1HoistId));
                }

                fake.PushCompleted(devId, corr);
            }

            if (!reportedFull
                && notifier.CompletedEvents.Any(e => e.TaskType == TransferTaskType.Charge)
                && shuttle1Pos == new Position(3, 4, 2))
            {
                reportedFull = true;
                shuttle1Battery = 95.0;
                fake.PushStatus(new DeviceStatus(
                    "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
                    shuttle1Pos, shuttle1Battery, ChargingState.FullyCharged));
                fake.PostWakeup("xlayer-full-charged");
            }

            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskType == TransferTaskType.Charge);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskType == TransferTaskType.LeaveCharger);

        // 验证充电目标是 2 层 CHG-L02，且充满离桩最终停靠在安全待命格 (3,2,2)，绝未堵在门口 (2,4,2) 或瓶颈 (1,4,2)
        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var all = await tasks.ListAllAsync();
            var chargeTask = Assert.Single(all, t => t.Type == TransferTaskType.Charge);
            Assert.Equal("CHG-L02", chargeTask.TargetCode);

            var leaveTask = Assert.Single(all, t => t.Type == TransferTaskType.LeaveCharger);
            Assert.Equal("R3-C02-L02", leaveTask.TargetCode);
        }

        Assert.Equal(new Position(3, 2, 2), shuttle1Pos);
        await engine.StopAsync(CancellationToken.None);
    }
```

- [ ] **Step 2: 运行后端全量构建与全量单元测试**

Run:
1. `dotnet build WcsDemoSolution\WcsDemoSolution.sln -p:UseSharedCompilation=false -m:1`（沙箱内）
2. `dotnet test WcsDemoSolution\WcsDemoSolution.sln --no-build`（`BypassSandbox: true`）
Expected: 0 警告 0 错误，后端全部离线测试全绿（MySQL 集成测试离线自动跳过）。

- [ ] **Step 3: 确认前端构建与测试零受影响**

Run: `Set-Location WcsDemoSolution\src\WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm test -- --run }`
Expected: typecheck 与 Vitest 全绿。

- [ ] **Step 4: 同步文档并提交 Task 4 变更**

更新 `WcsDemoSolution/docs/progress.md`（新增本次修复阶段记录与测试总数统计）与 `CLAUDE.md`（同步最新交付摘要与测试数）。

```powershell
git add WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs WcsDemoSolution/docs/progress.md CLAUDE.md
git commit -m "test(wcs): add cross-layer charging and safe leave-charger e2e test and update docs"
```
