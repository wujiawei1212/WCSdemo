# 提升机跨层独占占用与开始选车调度修复 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 根治多任务多穿梭车争抢同一台提升机导致来回升降的问题：确保任务仅在真正进入开始状态时选车、跨层前先选定并独占占用空闲提升机再移动穿梭车（无空闲提升机时原地等待）、直至穿梭车到达目标层并完成出梯后才释放提升机，且在路径冲突超时重算路径发现其他空闲未占用提升机可达时原子占用新提升机并释放旧提升机。

**Architecture:** 在 `SpaceReservationManager` 中补充井道空闲查询、井道锁任务归属校验及原子轿厢锁切换（`TrySwitchHoistCabin`）；在 `HoistScheduler.SelectBestHoist` 中增加 `requireFreeAndIdle` 与 `requireConflictFreeApproach` 过滤能力；在 `ExecutionStage` 中为 `HoistTransferSubState` 新增初始态 `WaitingHoistAcquire`，使 `WcsEngine` 在进入跨层阶段时先动态抢占空闲提升机（复用 `HoistCabin` 独占锁）再进入 `ApproachingAndCallingLift` 推进车梯移动，并修正 `HandleStatusReportedAsync`、`TryAcquireHoistShaft`、`DispatchQueuedTasksAsync` 及路径冲突超时改道链路。

**Tech Stack:** .NET 10 / C# 13, xUnit, EF Core 9 InMemory (`WcsDemo.Wcs`, `WcsDemo.Wcs.Tests`)

**Spec:** 用户问题 1 规格说明（2026年12月03日）及 `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`

## Global Constraints

- 遵守仓库架构依赖方向：`Domain`/`Contracts` 零依赖，本次改动仅限 `WcsDemo.Wcs` 与 `WcsDemo.Wcs.Tests`，零数据库迁移。
- 文档与代码注释使用中文，日期格式为 `YYYY年MM月DD日`。
- Windows PowerShell 5.1 环境下串联命令使用 `;` 与 `if ($LASTEXITCODE -eq 0)`，不使用 `&&`；沙箱内构建附带 `-p:UseSharedCompilation=false -m:1`。
- 严禁破坏既有防坠机（禁止普通 `MoveTo` 进出 `HoistAccess`）、双设备异步呼梯、输送线口独占锁与人工复位能力。

---

## 问题根因评估摘要

| 缺陷点 | 现状代码位置 | 根因与后果 | 修复策略 |
| --- | --- | --- | --- |
| 1. 跨层前未占用提升机即并发呼梯 | `WcsEngine.cs:868-869`, `1089-1204` | `HoistTransferStage` 直接进入 `ApproachingAndCallingLift`；空箱呼梯到达源层后释放 `HoistShaft`（`WcsEngine.cs:597`），此时穿梭车尚未到位、`HoistCabin` 尚未加锁，另一任务立刻把同一台提升机叫往另一层，引发来回升降乒乓 | 新增 `HoistTransferSubState.WaitingHoistAcquire`；先以 `requireFreeAndIdle: true` 选梯并 `TryAcquireHoistCabin` 独占占用，再推进穿梭车移动与呼梯；无空闲梯时穿梭车原地等待不移动 |
| 2. 接近提升机期间状态上报会误清轿厢锁 | `WcsEngine.cs:439-445` | `holdingCabinForEnter` 未包含 `ApproachingAndCallingLift`，穿梭车 `InHoist=false` 上报会触发 `ReleaseHoistCabinsForShuttle` 误清锁；同时空箱呼梯 `TryAcquireHoistShaft` 传 `allowedShuttleInCabin: null` 会拦截持锁者自身呼梯 | `holdingCabinForTransfer` 包含 `ApproachingAndCallingLift`；空箱呼梯传入 `allowedShuttleInCabin: hoist.ShuttleId`；仅在 `ExitingHoist` 完成后释放 `HoistCabin` |
| 3. 排队期提前选车与提前冻结提升机 | `WcsEngine.cs:2005-2116`, `TransferTaskOrchestrator.cs:460-476` | 入库任务在源输送线已被占用/有货/繁忙时仍立即选车并 `task.Start()`，提前锁定空闲穿梭车；且多段跨层任务在建阶段时一次性静态选定后续提升机 | 新入库任务在源输送线不可用时保持 `Queued` 不选车；跨层阶段在 `WaitingHoistAcquire` 实时动态选梯并占用 |
| 4. 路径冲突超时改道未切换提升机占用 | `WcsEngine.cs:1486-1565`, `1831-1972` | 仅等候格物理被占时触发改选提升机，中间过道冲突超时未尝试改选空闲可达备用梯；且 `TryReselectHoistOnWaitTimeoutAsync` 未释放旧梯锁、未占用新梯锁；`ReleaseHoistShaft` 未校验 `TaskId` 存在跨任务误释风险 | 新增原子 `TrySwitchHoistCabin` 与 `ReleaseHoistShaft(..., expectedTaskId)`；中间路径冲突超时且原梯无绕行路径时，校验并原子切换至空闲未占用且可达的备用提升机 |

---

## 文件改动清单

- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/HoistScheduler.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`
- Modify: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs`
- Modify: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`
- Modify（阶段收尾）: `WcsDemoSolution/docs/progress.md`, `CLAUDE.md`

---

### Task 1: SpaceReservationManager 提升机原子切换与井道锁归属保护

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs:217-248, 359-371, 648-658`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs`

**Interfaces:**
- Produces:
  - `SpaceReservationManager.TrySwitchHoistCabin(string shuttleId, long taskId, string oldHoistId, string newHoistId, out string? conflictResourceKey) : bool`
  - `SpaceReservationManager.IsHoistShaftFree(string hoistId) : bool`
  - `SpaceReservationManager.ReleaseHoistShaft(string hoistId, long? expectedTaskId = null) : void`

- [ ] **Step 1: Write failing unit tests in `SpaceReservationAndRoutingTests.cs`**

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs` 末尾追加以下测试用例：

```csharp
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
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~TrySwitchHoistCabin|FullyQualifiedName~IsHoistShaftFree"`
Expected: FAIL（编译错误：`TrySwitchHoistCabin`、`IsHoistShaftFree` 不存在，`ReleaseHoistShaft` 无 `expectedTaskId` 重载）。

- [ ] **Step 3: Implement minimal changes in `SpaceReservationManager.cs`**

1. 在 `ReleaseHoistCabin` 后新增 `TrySwitchHoistCabin`：

```csharp
    /// <summary>原子切换提升机独占占用：先校验并锁定新提升机，成功后再释放旧提升机，失败时不丢失旧锁。</summary>
    public bool TrySwitchHoistCabin(
        string shuttleId,
        long taskId,
        string oldHoistId,
        string newHoistId,
        out string? conflictResourceKey)
    {
        conflictResourceKey = null;
        var oldKey = ReservationResourceKey.HoistCabin(oldHoistId);
        var newKey = ReservationResourceKey.HoistCabin(newHoistId);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (IsOccupiedByOther(newKey, shuttleId))
            {
                conflictResourceKey = newKey.ToKeyString();
                return false;
            }

            _reservations[newKey] = new ReservationEntry(
                newKey, shuttleId, taskId, ReservationKind.Exclusive, StepDirection.None, now);

            if (oldKey != newKey
                && _reservations.TryGetValue(oldKey, out var oldEntry)
                && string.Equals(oldEntry.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(oldKey);
            }

            return true;
        }
    }
```

2. 更新 `ReleaseHoistShaft` 增加可选 `expectedTaskId`：

```csharp
    public void ReleaseHoistShaft(string hoistId, long? expectedTaskId = null)
    {
        var shaftKey = ReservationResourceKey.HoistShaft(hoistId);
        lock (_gate)
        {
            if (_reservations.TryGetValue(shaftKey, out var entry)
                && string.Equals(entry.DeviceId, hoistId, StringComparison.OrdinalIgnoreCase)
                && (!expectedTaskId.HasValue || entry.TaskId == expectedTaskId.Value))
            {
                _reservations.Remove(shaftKey);
            }
        }
    }
```

3. 在 `IsHoistCabinFree` 后新增 `IsHoistShaftFree`：

```csharp
    public bool IsHoistShaftFree(string hoistId)
    {
        var shaftKey = ReservationResourceKey.HoistShaft(hoistId);
        lock (_gate)
            return !_reservations.ContainsKey(shaftKey);
    }
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~SpaceReservationAndRoutingTests"`
Expected: PASS

- [ ] **Step 5: Commit**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs
git commit -m "feat(wcs): add atomic hoist cabin switch and task-scoped shaft release"
```

---

### Task 2: HoistScheduler 支持仅选空闲未占用提升机与无冲突可达校验

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/HoistScheduler.cs:33-182`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs`

**Interfaces:**
- Consumes: `SpaceReservationManager.IsHoistShaftFree(string)`, `HoistTaskPolicy.CanDispatchLiftMove(...)`
- Produces:
  - `HoistScheduler.SelectBestHoist(WcsGridTopology topology, string shuttleId, GridCoord shuttleCoord, int sourceLayer, int targetLayer, bool isLoaded, IReadOnlySet<GridCoord> blockedCargoCells, GridCoord? targetCoord = null, IReadOnlySet<string>? excludeHoistIds = null, bool requireFreeAndIdle = false, bool requireConflictFreeApproach = false, IReadOnlySet<GridCoord>? extraDynamicAvoid = null) : HoistSelection?`

- [ ] **Step 1: Write failing unit tests in `SpaceReservationAndRoutingTests.cs`**

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs` 末尾追加以下测试：

```csharp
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
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~HoistScheduler_Require"`
Expected: FAIL（编译错误：`SelectBestHoist` 尚无 `requireFreeAndIdle` / `requireConflictFreeApproach` 参数）。

- [ ] **Step 3: Implement minimal changes in `HoistScheduler.cs`**

修改 `HoistScheduler.SelectBestHoist` 签名与筛选逻辑：

```csharp
    public HoistSelection? SelectBestHoist(
        WcsGridTopology topology,
        string shuttleId,
        GridCoord shuttleCoord,
        int sourceLayer,
        int targetLayer,
        bool isLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells,
        GridCoord? targetCoord = null,
        IReadOnlySet<string>? excludeHoistIds = null,
        bool requireFreeAndIdle = false,
        bool requireConflictFreeApproach = false,
        IReadOnlySet<GridCoord>? extraDynamicAvoid = null)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);
        var dynamicAvoid = _reservations.GetOccupiedCellsByOthers(shuttleId);
        var approachDynamicAvoid = requireConflictFreeApproach
            ? _reservations.GetPhysicalCellsByOthers(shuttleId)
            : dynamicAvoid;

        if (extraDynamicAvoid is not null)
        {
            foreach (var c in extraDynamicAvoid)
            {
                dynamicAvoid.Add(c);
                approachDynamicAvoid.Add(c);
            }
        }

        HoistSelection? best = null;
        foreach (var lift in topology.GetLifts())
        {
            if (excludeHoistIds is not null && excludeHoistIds.Contains(lift.DeviceId))
                continue;

            var srcAccess = topology.GetHoistAccess(lift.DeviceId, sourceLayer);
            var dstAccess = topology.GetHoistAccess(lift.DeviceId, targetLayer);
            if (!srcAccess.HasValue || !dstAccess.HasValue)
                continue;

            var liftState = _stateStore.TryGet(lift.DeviceId);
            if (liftState is not null && liftState.State is DeviceRunState.Fault or DeviceRunState.Offline)
                continue;

            if (requireFreeAndIdle)
            {
                if (!HoistTaskPolicy.CanDispatchLiftMove(
                        LiftTaskKind.EmptyMove, lift.DeviceId, shuttleId, _stateStore, _reservations, out _)
                    || !_reservations.IsHoistShaftFree(lift.DeviceId))
                {
                    continue;
                }
            }
```

并在源层外侧等候格寻路处使用 `approachDynamicAvoid` 与 `requireConflictFreeApproach`：

```csharp
            foreach (var waitCell in sourceWaitCells)
            {
                if (occupiedStations.Contains(waitCell))
                    continue;
                if (isLoaded && waitCell != shuttleCoord && blockedCargoCells.Contains(waitCell))
                    continue;
                if (requireConflictFreeApproach && waitCell != shuttleCoord && approachDynamicAvoid.Contains(waitCell))
                    continue;

                var pathToWait = _routePlanner.FindPath(
                    topology,
                    shuttleCoord,
                    waitCell,
                    isLoaded,
                    blockedCargoCells,
                    occupiedStations,
                    approachDynamicAvoid,
                    preferConflictFree: true,
                    allowFallbackOnDynamicBlock: !requireConflictFreeApproach,
                    avoidGoalIfDynamicBlocked: requireConflictFreeApproach,
                    allowHoistAccess: false);
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~SpaceReservationAndRoutingTests"`
Expected: PASS

- [ ] **Step 5: Commit**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Routing/HoistScheduler.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs
git commit -m "feat(wcs): support free-only and conflict-free hoist selection"
```


---

### Task 3: ExecutionStage 与 WcsEngine — 开始状态选车、提升机先占后走、出梯释放与路径冲突超时切换

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs:59-77`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:436-446, 590-639, 867-870, 956-963, 1072-1205, 1486-1565, 1610-1972, 1974-2122, 2330-2348, 2862-2886`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`

**Interfaces:**
- Consumes:
  - `SpaceReservationManager.TrySwitchHoistCabin(...)`
  - `SpaceReservationManager.ReleaseHoistShaft(string hoistId, long? expectedTaskId = null)`
  - `HoistScheduler.SelectBestHoist(..., requireFreeAndIdle, requireConflictFreeApproach, extraDynamicAvoid)`
- Produces:
  - `HoistTransferSubState.WaitingHoistAcquire`
  - `WcsEngine` 完整 6 态跨层状态机（`WaitingHoistAcquire` → `ApproachingAndCallingLift` → `EnteringHoist` → `WaitingLiftAcquire` → `MovingLift` → `ExitingHoist`）
  - 源输送线不可用时新入库任务保持 `Queued` 不提前选车
  - 路径冲突超时时自动探测并原子切换至空闲未占用且可达的备用提升机

- [ ] **Step 1: Write failing integration tests in `WcsEngineTests.cs`**

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` 末尾新增 4 个端到端单测，精准覆盖问题 1 的全部需求点：

```csharp
    [Fact]
    public async Task TwoCrossLayerTasks_SingleAvailableHoist_SecondShuttleWaitsWithoutMovingUntilFirstExitsHoist()
    {
        var dbName = $"wcs-hoist-exclusive-1-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long task1Id;
        long task2Id;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var t1 = new TransferTask("TSK-HOIST-EX-1", TransferTaskType.LeaveCharger, 90, "R3-C02-L01", "R2-C02-L02", "SHUTTLE-01");
            var t2 = new TransferTask("TSK-HOIST-EX-2", TransferTaskType.LeaveCharger, 80, "R3-C03-L02", "R2-C03-L01", "SHUTTLE-02");
            await tasks.AddAsync(t1);
            await tasks.AddAsync(t2);
            await db.SaveChangesAsync();
            task1Id = t1.Id;
            task2Id = t2.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // 仅 LIFT-01 可用（位于 L2），LIFT-02 离线；SHUTTLE-01 在 L1 (3,2,1)，SHUTTLE-02 在 L2 (3,3,2)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Offline, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 3, 2), 85));
        fake.PostWakeup("two-cross-start");

        // 等待 SHUTTLE-01 抢占 LIFT-01 并同时下发 SHUTTLE-01.MoveTo 与 LIFT-01.MoveTo(layer=1)
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !(fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo)
                && fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo)))
        {
            await Task.Delay(20);
        }

        var reservations = sp.GetRequiredService<SpaceReservationManager>();
        Assert.False(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));
        Assert.True(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-01"));

        // 关键断言 1：LIFT-01 已被任务 1 占用，任务 2 的 SHUTTLE-02 在未占到提升机前严禁移动，也不得反向呼梯
        await Task.Delay(80);
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02" && t.Command == DeviceCommands.MoveTo);
        Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);

        // 让 LIFT-01 先抵达 L1 完成空箱呼梯，此时 SHUTTLE-01 仍在路上尚未进梯；验证 LIFT-01 不会被 SHUTTLE-02 叫回 L2（根治来回升降）
        var liftCall1 = fake.SentTasks.Single(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);
        fake.PushAccepted("LIFT-01", liftCall1.CorrelationId);
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushCompleted("LIFT-01", liftCall1.CorrelationId);
        await Task.Delay(80);
        Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02" && t.Command == DeviceCommands.MoveTo);

        // 驱动双任务完整跑完，验证在 SHUTTLE-01 完成 ExitHoist 之前 SHUTTLE-02 绝未收到 MoveTo
        var handled = 0;
        var pos1 = new Position(3, 2, 1);
        var pos2 = new Position(3, 3, 2);
        var inHoist1 = false;
        var inHoist2 = false;
        string? hoist1 = null;
        string? hoist2 = null;
        var shuttle1ExitedHoist = false;

        deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline
            && (notifier.CompletedEvents.All(e => e.TaskId != task1Id)
                || notifier.CompletedEvents.All(e => e.TaskId != task2Id)))
        {
            while (handled < fake.SentTasks.Count)
            {
                var sent = fake.SentTasks[handled++];
                if (sent.CorrelationId == liftCall1.CorrelationId)
                    continue;

                if (!shuttle1ExitedHoist)
                    Assert.False(sent.DeviceId == "SHUTTLE-02" && sent.Command == DeviceCommands.MoveTo,
                        "SHUTTLE-01 尚未出提升机，SHUTTLE-02 不得提前移动");

                fake.PushAccepted(sent.DeviceId, sent.CorrelationId);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(sent.Args);
                if (sent.DeviceId == "LIFT-01")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, layer)));
                    if (inHoist1)
                    {
                        pos1 = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, pos1, 84, InHoist: true, HoistId: hoist1));
                    }
                    if (inHoist2)
                    {
                        pos2 = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, pos2, 84, InHoist: true, HoistId: hoist2));
                    }
                }
                else if (sent.DeviceId == "SHUTTLE-01")
                {
                    if (sent.Command == DeviceCommands.MoveTo)
                        pos1 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos1.Layer);
                    else if (sent.Command == DeviceCommands.EnterHoist)
                    {
                        inHoist1 = true;
                        hoist1 = json.GetProperty("hoistId").GetString();
                        pos1 = new Position(1, 1, pos1.Layer);
                    }
                    else if (sent.Command == DeviceCommands.ExitHoist)
                    {
                        inHoist1 = false;
                        hoist1 = null;
                        shuttle1ExitedHoist = true;
                        pos1 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos1.Layer);
                    }
                    fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, pos1, 83, InHoist: inHoist1, HoistId: hoist1));
                }
                else if (sent.DeviceId == "SHUTTLE-02")
                {
                    if (sent.Command == DeviceCommands.MoveTo)
                        pos2 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos2.Layer);
                    else if (sent.Command == DeviceCommands.EnterHoist)
                    {
                        inHoist2 = true;
                        hoist2 = json.GetProperty("hoistId").GetString();
                        pos2 = new Position(1, 1, pos2.Layer);
                    }
                    else if (sent.Command == DeviceCommands.ExitHoist)
                    {
                        inHoist2 = false;
                        hoist2 = null;
                        pos2 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos2.Layer);
                    }
                    fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, pos2, 83, InHoist: inHoist2, HoistId: hoist2));
                }
                fake.PushCompleted(sent.DeviceId, sent.CorrelationId);
            }
            await Task.Delay(20);
        }

        Assert.True(shuttle1ExitedHoist);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == task1Id);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == task2Id);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TwoCrossLayerTasks_TwoFreeHoists_AcquireDistinctHoistsInParallel()
    {
        var dbName = $"wcs-hoist-parallel-2-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // 两台车都靠近 LIFT-01，但 LIFT-02 也空闲：第一台占 LIFT-01，第二台必须立刻占用 LIFT-02 并行推进
            await tasks.AddAsync(new TransferTask("TSK-PAR-1", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R2-C02-L02", "SHUTTLE-01"));
            await tasks.AddAsync(new TransferTask("TSK-PAR-2", TransferTaskType.LeaveCharger, 80, "R3-C02-L01", "R2-C03-L02", "SHUTTLE-02"));
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85));
        fake.PostWakeup("two-hoists-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !(fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo)
                && fake.SentTasks.Any(t => t.DeviceId == "LIFT-02" && t.Command == DeviceCommands.MoveTo)))
        {
            await Task.Delay(20);
        }

        var reservations = sp.GetRequiredService<SpaceReservationManager>();
        Assert.True(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-01"));
        Assert.False(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));
        Assert.True(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-02"));
        Assert.False(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-01"));
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TwoQueuedInboundTasks_SharedConveyor_SecondTaskRemainsQueuedWithoutSelectingShuttle()
    {
        var dbName = $"wcs-queued-no-shuttle-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item1 = await items.CreateAsync("SKU-Q1", "排队物料1", "1x1");
            var item2 = await items.CreateAsync("SKU-Q2", "排队物料2", "1x1");
            var order = await inbound.CreateAsync("IN-QUEUE-2", [new OrderLineInput(item1.Id, 1), new OrderLineInput(item2.Id, 1)]);
            await inbound.ReceiveAsync(order.OrderNo);
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PostWakeup("queued-inbound-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        await Task.Delay(80);

        // 仅 1 个任务进入 Executing 并选车，第 2 个任务仍为 Queued，不提前占用第 2 台穿梭车
        Assert.Equal(1, engine.GetHealthSnapshot().ActiveTaskCount);
        using (var verifyScope = sp.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var statuses = await db.TransferTasks.Select(t => t.Status).ToListAsync();
            Assert.Equal(1, statuses.Count(s => s == TransferTaskStatus.Executing));
            Assert.Equal(1, statuses.Count(s => s == TransferTaskStatus.Queued));
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerApproach_CorridorPathConflictTimeout_SwitchesToFreeAlternativeHoistAndReleasesOldHoist()
    {
        var dbName = $"wcs-corridor-switch-hoist-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-CORR-SW", TransferTaskType.LeaveCharger, 90, "R2-C03-L01", "R2-C02-L02", "SHUTTLE-01");
            task.Start();
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-01 在 (2,3,1)，已占用 LIFT-01 准备前往 (2,1,1)；
        // 中间通道 (2,2,1) 与 (1,2,1) 与 (3,2,1) 全部被他车物理堵死，导致无法到达 LIFT-01，而右侧 LIFT-02 在 L1 空闲未占用且可达
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 85));

        var reservations = sp.GetRequiredService<SpaceReservationManager>();
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-2", new WcsDemo.Wcs.Topology.GridCoord(1, 3, 2));
        Assert.True(reservations.TryAcquireHoistCabin("SHUTTLE-01", taskId, "LIFT-01", out _));

        var ctx = new TaskExecutionContext(
            taskId,
            "TSK-CORR-SW",
            TransferTaskType.LeaveCharger,
            "SHUTTLE-01",
            [new ShuttleMoveStage("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(2, 2, 2), IsLoaded: false)])
        {
            CurrentStage = new HoistTransferStage(
                "SHUTTLE-01",
                "LIFT-01",
                SourceLayer: 1,
                TargetLayer: 2,
                SourceAccess: new WcsDemo.Wcs.Topology.GridCoord(1, 1, 1),
                SourceWaitingCoord: new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1),
                TargetAccess: new WcsDemo.Wcs.Topology.GridCoord(2, 1, 1),
                TargetExitCoord: new WcsDemo.Wcs.Topology.GridCoord(2, 2, 1),
                IsLoaded: false),
            HoistSubState = HoistTransferSubState.ApproachingAndCallingLift,
        };
        engine.RegisterActiveTaskForTest(ctx);
        fake.PostWakeup("corridor-wait-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);
        Assert.NotEmpty(notifier.WaitingEvents);

        // 推进 61s 触发路径冲突超时重算：应占用 LIFT-02 并释放 LIFT-01
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("corridor-wait-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count == 0)
            await Task.Delay(20);
        Assert.Contains(notifier.ReroutedEvents, e => e.Succeeded);

        // 关键锁校验：旧提升机 LIFT-01 已释放，新提升机 LIFT-02 已被 SHUTTLE-01 独占占用
        Assert.True(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));
        Assert.True(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-01"));
        Assert.False(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-02"));

        await engine.StopAsync(CancellationToken.None);
    }
```

- [ ] **Step 2: Run new tests to verify they fail**

Run: `dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~TwoCrossLayerTasks_|FullyQualifiedName~SecondTaskRemainsQueuedWithoutSelectingShuttle|FullyQualifiedName~CorridorPathConflictTimeout"`
Expected: FAIL（`SHUTTLE-02` 提前移动、第 2 个入库任务提前进入 Executing、中间走廊冲突超时未切换至 `LIFT-02` 并释放 `LIFT-01`）。

- [ ] **Step 3: Update `ExecutionStage.cs`**

在 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs` 中将 `HoistTransferSubState` 扩展为 6 态（新增首位 `WaitingHoistAcquire`）：

```csharp
/// <summary>穿梭车乘提升机跨层 6 态子状态机。</summary>
public enum HoistTransferSubState
{
    /// <summary>尚未占用提升机：原地等待并动态选取空闲未占用提升机，占用成功前不移动穿梭车。</summary>
    WaitingHoistAcquire,

    /// <summary>已独占占用提升机：异步并发推进穿梭车到源层外侧等候格，同时提升机空箱升降到源层。</summary>
    ApproachingAndCallingLift,

    /// <summary>双到位后下发 1 格进梯指令。</summary>
    EnteringHoist,

    /// <summary>穿梭车已入梯且空闲，锁定井道、目标层井道口及可用外侧出梯格。</summary>
    WaitingLiftAcquire,

    /// <summary>提升机载车升降至目标层。</summary>
    MovingLift,

    /// <summary>提升机到达并空闲后，穿梭车 1 格驶出至目标层外侧格，出梯完成后释放提升机占用。</summary>
    ExitingHoist,
}
```

- [ ] **Step 4: Update `WcsEngine.cs`**

按以下 7 个精准修改点更新 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`：

1. **内部枚举 `MoveTimeoutOutcome`（放在 `WcsEngine` 私有类型区域）**：
```csharp
    private enum MoveTimeoutOutcome
    {
        NotHandled,
        ResumedOrRerouted,
        HoistSwitched,
    }
```

2. **`HandleStatusReportedAsync`（约 L439-445）**：把 `ApproachingAndCallingLift` 纳入持锁保护，避免接近提升机期间 `InHoist == false` 状态上报误清 `HoistCabin`：
```csharp
                    var holdingCabinForTransfer = activeCtx?.CurrentStage is HoistTransferStage
                        && activeCtx.HoistSubState is HoistTransferSubState.ApproachingAndCallingLift
                            or HoistTransferSubState.EnteringHoist
                            or HoistTransferSubState.WaitingLiftAcquire
                            or HoistTransferSubState.MovingLift
                            or HoistTransferSubState.ExitingHoist;
                    if (!holdingCabinForTransfer && activeCtx?.CurrentStage is not ShuttleExitHoistStage)
                        _reservations.ReleaseHoistCabinsForShuttle(runtime.DeviceId);
```

3. **`HandleTaskCompletedAsync`（L597, L613, L635）与 `FailStepAndTaskAsync`（L2332, L2343）**：调用 `_reservations.ReleaseHoistShaft(hoistId, expectedTaskId: ctx.TaskId)`，防止跨任务误释井道锁。

4. **`AdvanceTaskAsync`（L868-869）**：出队 `HoistTransferStage` 时初始子状态设为 `HoistTransferSubState.WaitingHoistAcquire`：
```csharp
                ctx.CurrentStage = ctx.StageQueue.Dequeue();
                if (ctx.CurrentStage is HoistTransferStage)
                    ctx.HoistSubState = HoistTransferSubState.WaitingHoistAcquire;
```

5. **`ProcessHoistTransferStageAsync`（L1087-1205）**：
   - 新增 `case HoistTransferSubState.WaitingHoistAcquire:` 分支：
     - 校验 `shuttleState.Position is GridCoord shuttleCoord` 且 `shuttleState.State == DeviceRunState.Idle` 且 `!ctx.HasAnyInFlight`。
     - 计算 `targetCoord`（若队列下一阶段是目标层 `ShuttleMoveStage` 取其 `Target`，否则取 `hoist.TargetExitCoord`）。
     - 调用 `_hoistScheduler.SelectBestHoist(topology, hoist.ShuttleId, shuttleCoord, hoist.SourceLayer, hoist.TargetLayer, hoist.IsLoaded, blockedCargo, targetCoord, requireFreeAndIdle: true)`。
     - 若选到空闲提升机 `selected` 且 `_reservations.TryAcquireHoistCabin(hoist.ShuttleId, ctx.TaskId, selected.HoistId, out var cabinConflict)` 成功：
       - 生成 `updatedStage`（使用 `selected.HoistId` 与对应出入梯坐标），赋值 `ctx.CurrentStage = updatedStage`，调用 `EnsurePostHoistMoveIfNeeded(ctx, hoist.TargetExitCoord, selected.TargetExitCoord, hoist.ShuttleId, hoist.IsLoaded)`。
       - `ClearWaiting(ctx)`，置 `ctx.HoistSubState = HoistTransferSubState.ApproachingAndCallingLift`（同 tick 立即进入接近与呼梯）。
     - 若无空闲提升机（`selected is null` 或 `TryAcquireHoistCabin` 失败）：
       - **不移动穿梭车、不呼梯**；通过 `HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind.EmptyMove, hoist.HoistId, hoist.ShuttleId, _stateStore, _reservations, out var waitReason)` 获取明确等待键（兜底 `$"HoistAvailable(L{hoist.SourceLayer}->L{hoist.TargetLayer})"`），调用 `await RecordWaitingAsync(ctx, hoist.ShuttleId, waitReason, now, ct)` 并 `return`。
   - 在 `case HoistTransferSubState.ApproachingAndCallingLift:` 中：
     - 确认当前仍持有 `hoist.HoistId` 的轿厢占用（若因外力被释放则退回 `WaitingHoistAcquire` 重新申请）。
     - 空箱呼梯处（L1152-1154）将 `allowedShuttleInCabin: null` 改为 `allowedShuttleInCabin: hoist.ShuttleId`，允许持锁者调用自己已占用的提升机。
     - `AdvanceShuttleMoveTowardAsync` 若返回 `hoistSwitched == true`（路径冲突超时切换了新提升机），直接 `return` 让外层 `AdvanceTaskAsync` 立即推进新 `HoistTransferStage`。

6. **`TryReselectHoistOnWaitTimeoutAsync`（L1486-1565）与 `TryHandleMoveWaitTimeoutAsync`（L1831-1972）**：
   - `TryReselectHoistOnWaitTimeoutAsync` 增加 `bool requireConflictFreeApproach = false` 参数：
     - 调用 `_hoistScheduler.SelectBestHoist(..., excludeHoistIds: exclude, requireFreeAndIdle: true, requireConflictFreeApproach: requireConflictFreeApproach, extraDynamicAvoid: occupiedConveyors)`。
     - 使用 `_reservations.TrySwitchHoistCabin(hoist.ShuttleId, ctx.TaskId, hoist.HoistId, alt.HoistId, out _)` 原子占用新提升机并释放旧提升机；失败则返回 `false`。
     - 成功后更新 `ctx.CurrentStage`、`EnsurePostHoistMoveIfNeeded`、写 `TaskEventType.Reroute` 并推送 `NotifyTaskReroutedAsync`。
   - `TryHandleMoveWaitTimeoutAsync` 返回 `Task<MoveTimeoutOutcome>`：
     - 当 Tier 1 与 Tier 2 同层绕行均无解时，若 `ctx.CurrentStage is HoistTransferStage currentHoist && ctx.HoistSubState == HoistTransferSubState.ApproachingAndCallingLift`：
       - 若 `!ctx.HasInFlightForDevice(currentHoist.HoistId)`，调用 `await TryReselectHoistOnWaitTimeoutAsync(ctx, currentHoist, currentCoord, now, ct, requireConflictFreeApproach: true)`；若返回 `true`，直接返回 `MoveTimeoutOutcome.HoistSwitched`（不计入改道失败）。
       - 若 `ctx.HasInFlightForDevice(currentHoist.HoistId)`，暂不判 `REROUTE_LIMIT_EXCEEDED`，直接返回 `MoveTimeoutOutcome.NotHandled` 等待旧提升机本步完成。
   - `AdvanceShuttleMoveTowardAsync` 返回 `Task<bool>`（`true` 表示已切换提升机），在调用 `TryHandleMoveWaitTimeoutAsync` 后若结果为 `MoveTimeoutOutcome.HoistSwitched` 立即返回 `true`。

7. **`DispatchQueuedTasksAsync`（L2005-2116）与 `IsTaskAssociatedWithDevice`（L2874）**：
   - 在 `DispatchQueuedTasksAsync` 中维护 `var claimedInboundConveyors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);`。
   - 对新入库任务（`task.Type == TransferTaskType.Inbound && string.IsNullOrWhiteSpace(priorShuttleId)`），在调用 `SelectShuttleForTask` 之前先校验源输送线是否空闲可用：
     - 解析 `conveyorId`；若 `claimedInboundConveyors.Contains(conveyorId)`、或 `_reservations.IsConveyorPortOccupied(conveyorId, excludeTaskId: task.Id)`、或输送线状态为 `Fault`/`Offline`/`Busy`/`IsLoaded`、或存在其他活跃任务 `HasInFlightForDevice(conveyorId)` / `HeldConveyorId == conveyorId`，则 `continue`（保持 `Queued` 状态，不选穿梭车）。
     - 成功 `task.Start()` 后将 `conveyorId` 加入 `claimedInboundConveyors`。
   - 在 `IsTaskAssociatedWithDevice` 中，对于 `HoistTransferStage h`，仅当 `ctx.HoistSubState != HoistTransferSubState.WaitingHoistAcquire` 时才按 `h.HoistId` 关联。

- [ ] **Step 5: Align existing tests whose fixture depended on premature hoist binding**

检查并按需调整 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` 中受新语义影响的既有测试：
1. `CrossLayerApproach_WaitTimeout_ReselectsIdleAlternativeHoist`（L2819）：原测试让两台梯初始均 Busy、61s 后释放 `LIFT-02`；在新语义下 `SHUTTLE-01` 在 `WaitingHoistAcquire` 原地等待不移动，一旦 `LIFT-02` 变空闲即立刻抢占并完成（无需空等 60s 触发 `ReroutedEvent`）。将其断言更新为验证：`LIFT-02` 释放前 `SHUTTLE-01` 不移动且发出 `WaitingEvents`，释放后立即占用 `LIFT-02` 完成跨层任务。
2. `CrossLayerApproach_SourceWaitingCellPhysicallyBlocked_WaitTimeoutSwitchesToAltWaitingCell`（L2936）与 `CrossLayerApproach_AllSourceWaitingCellsPhysicallyBlocked_WaitTimeoutReselectsAlternativeHoist`（L3068）：若测试意图模拟“已占定 `LIFT-01` 进入 `ApproachingAndCallingLift` 后等候格被他车占用”，则在 `TaskExecutionContext` 初始化时直接设置 `CurrentStage = new HoistTransferStage(...)`、`HoistSubState = HoistTransferSubState.ApproachingAndCallingLift` 并调用 `reservations.TryAcquireHoistCabin("SHUTTLE-01", taskId, "LIFT-01", out _)`，确保精准测试接近阶段等候格被占超时切换及旧梯锁释放。

- [ ] **Step 6: Run full `WcsDemo.Wcs.Tests` suite**

Run: `dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj`
Expected: PASS（全部通过，0 失败）

- [ ] **Step 7: Commit**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs
git commit -m "fix(wcs): enforce hoist occupancy before shuttle approach and start-time shuttle selection"
```

---

### Task 4: 全量构建与测试验证、文档同步

**Files:**
- Modify: `WcsDemoSolution/docs/progress.md`
- Modify: `CLAUDE.md`

- [ ] **Step 1: Run full backend build and test suite**

Run: `dotnet build WcsDemoSolution/WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1`
Run: `dotnet test WcsDemoSolution/WcsDemoSolution.slnx --no-build --filter "Category!=MySqlIntegration"`
Expected: 全部后端测试全绿（0 失败，0 警告新增）。

- [ ] **Step 2: Sync documentation**

合并前更新 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md`，记录本次「提升机先占后走、出梯释放、开始状态选车与路径冲突超时切换提升机」修复要点及最新测试总数。

- [ ] **Step 3: Commit documentation**

```powershell
git add WcsDemoSolution/docs/progress.md CLAUDE.md
git commit -m "docs: record hoist exclusive occupancy and dispatch fix"
```
