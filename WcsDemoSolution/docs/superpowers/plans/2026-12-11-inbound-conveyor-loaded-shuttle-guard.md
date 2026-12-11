# 入库任务输送线格载货穿梭车防撞门禁实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 防止入库任务在源输送线格上停留或正驶入载货穿梭车时启动或下发入库输送，消除输送线送入托盘与格上载货穿梭车的货物碰撞风险，并在载货穿梭车驶离后自动恢复入库派单。

**Architecture:** 采用「WCS 调度双门禁 + 模拟器物理防撞互锁」三层纵深防护（零数据库迁移、零新外部依赖、零 API 契约破坏）：
1. **设备模拟器物理防撞互锁**：`SimulationWorld` 登记 `ShuttleSimulator` 并提供无锁序反转的 `FindLoadedShuttleAt(Position)`；`ConveyorSimulator.TryPlan` 在入库方向（`to > from`）检测到当前格存在载货且非轿厢内穿梭车时拒绝指令并返回 `CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE`。
2. **WCS 空间预约查询**：`SpaceReservationManager` 新增 `TryGetCellHolder(GridCoord, out string?)`，暴露指定网格坐标的当前物理占位或前瞻窗口持有者。
3. **WCS 调度引擎双门禁**：`WcsEngine` 新增统一的 `HasLoadedShuttleAtConveyor` 判定（覆盖物理停留含 Fault/Offline、刚完成 `Fetch` 尚未实报的 1ms 竞态窗口、载货移动会话及 `Cell` 预约），分别拦截在：
   - **门禁 1（`DispatchQueuedTasksAsync`）**：源输送线格有载货穿梭车时保持入库任务 `Queued`，不提前选车、不抢占闲时补电或中断充电；
   - **门禁 2（`ProcessCurrentStageAsync` 的 `ConveyorTransferStage`）**：已进入 `Executing` 的入库任务（如重启恢复或竞态）在**申请 `ConveyorPort` 独占锁之前**拦截并进入 `TaskWaiting`，杜绝与出库放货/离场载货车互锁死锁。

**Tech Stack:** .NET 10 / C#、`WcsDemo.DeviceSimulator`、`WcsDemo.Wcs`、xUnit。

**Spec:** 本修复严格遵循主设计文档 `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md` 中「空载穿梭车可穿梭于有货托盘下方、载货穿梭车禁止与货物重叠」与「模拟器硬件互锁 + WCS 调度避碰」双重安全原则，无需修改 WMS 单据接单逻辑（入库单正常生成 `Queued` 任务等待调度）。

---

## 问题评估与根因分析

### 1. 现状缺陷链路

1. **取货完成后立即释放输送线口锁**：`WcsEngine.HandleTaskCompletedAsync` 在入库 `ShuttleForkStage(IsFetch: true)` 完成瞬间即释放 `ConveyorPort` 锁，但此时刚取完货的穿梭车仍**载货停留在输送线格上**（尚未完成第一步 `MoveTo` 驶离）。
2. **WCS 派单门禁缺位**：
   - `WcsEngine.DispatchQueuedTasksAsync`（`WcsEngine.cs:2228-2254`）仅检查了 `ConveyorPort` 锁、输送线在线/空闲、`convState.IsLoaded` 与活跃任务在途，**未检查输送线格上是否有载货穿梭车停留或驶入**；
   - `WcsEngine.ProcessCurrentStageAsync`（`WcsEngine.cs:955-1004`）在 `ConveyorTransferStage { IsInbound: true }` 下发 `Transfer` 前同样未检查格上载货穿梭车。
3. **模拟器物理互锁缺位**：`ConveyorSimulator.TryPlan`（`ConveyorSimulator.cs:47-54`）仅校验了 `CONVEYOR_OCCUPIED`（输送线自身 `IsLoaded`），未校验 `SimulationWorld` 中是否有载货穿梭车停留在输送线格 `CurrentPosition`，导致冲突指令被直接受理并生成叠货碰撞。

### 2. 关键边界与防死锁论证

| 场景 | 期望行为 | 防死锁 / 安全性保障 |
| :--- | :--- | :--- |
| 载货车刚在输送线完成 `Fetch` 尚未离开 | 下一笔入库任务保持 `Queued`；待载货车完成第一步 `MoveTo` 驶离输送线格后立即启动 | 门禁 1 不占 `ConveyorPort` 锁、不阻挡载货车离开；`StatusReport` 抵达立即唤醒 `WcsEngine` |
| 载货车在输送线格上空闲/移动/故障/离线 | 入库任务保持 `Queued`（或 `Executing` 进入等待），不向输送线下发 `Transfer` | 即使载货车 `Fault`/`Offline`（已释放 `Cell` 预约），`DeviceStateStore` 仍保留其 `IsLoaded=true` 与 `Position`，仍能可靠拦截 |
| 载货车正驶向输送线格（出库放货或移库途经） | 持有 `Cell` 前瞻 `Window` 或载货 `MoveSession` 时即拦截入库启动，防止竞态撞货 | 门禁 2 在 `TryAcquireConveyorPort` **之前**返回，绝不抢占出库车放货所需的 `ConveyorPort` 锁 |
| 空载穿梭车（`IsLoaded == false`）停在输送线格上 | **允许**入库任务正常启动与输送线入库输送 | 空车低矮底盘可在托盘下方通行，避免单车停在输送线格时自身无法接单导致自锁 |
| 已入库启动且任务重发/重启恢复的 `ConveyorTransferStage` | 门禁 1（`stages[0]` 校验）与门禁 2（执行阶段校验）双重兜底，且绝不误中断其他车充电 | `stages[0]` 检查位于 `CancelIdleChargeTaskAsync` 与 `SendStopChargingAsync` 之前 |
| `SimulationWorld` 锁序安全 | `FindLoadedShuttleAt` 在 `_gate` 内浅拷贝穿梭车列表并**先释放 `_gate`**，再调用 `shuttle.Snapshot()` | 锁依赖图保持严格有向无环（DAG）：`Conveyor.Base._gate -> Shuttle.Base._gate / World._gate / Conveyor._cargoGate`，绝无死锁 |

---

## Global Constraints

- **依赖方向**：`WcsDemo.DeviceSimulator` 仅依赖 `WcsDemo.Contracts`；`WcsDemo.Wcs` 仅依赖 `WcsDemo.Domain` 与 `WcsDemo.Contracts`；零新增外部依赖、零数据库迁移。
- **不误伤空载车与出库输送**：仅在「入库方向」且输送线格存在**载货（`IsLoaded == true`）**非轿厢穿梭车时拦截；空载穿梭车与出库方向输送不受影响。
- **防死锁底线**：`ConveyorTransferStage` 必须在 `TryAcquireConveyorPort` 之前检查载货穿梭车占用；`DispatchQueuedTasksAsync` 的阶段兜底检查必须在抢占闲时补电与 `SendStopChargingAsync` 之前执行。
- **中文规范**：注释、告警与拒绝消息统一使用中文。
- **Windows / PowerShell 5.1 构建测试规范**：沙箱构建附带 `-p:UseSharedCompilation=false -m:1`；命令串联使用 `;` 而非 `&&`；`dotnet test` 使用 `BypassSandbox: true`。

---

## File Structure

| 操作 | 文件路径 | 职责 |
| :--- | :--- | :--- |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs` | 登记 `ShuttleSimulator`，新增锁安全的 `FindLoadedShuttleAt(Position)` |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs` | 入库 `Transfer` 增加 `CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE` 物理防撞校验 |
| **Modify** | `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/ConveyorHandoffTests.cs` | 新增模拟器载货车阻挡入库、离场恢复、空车放行、异格放行与出库不受限单测 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs` | 新增 `TryGetCellHolder(GridCoord, out string?)` 预约持有者查询 |
| **Modify** | `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs` | 补充 `TryGetCellHolder` 物理占位/窗口预约/释放查询单测 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs` | 新增 `HasLoadedShuttleAtConveyor` 并接入 `DispatchQueuedTasksAsync` 与 `ProcessCurrentStageAsync` 双门禁 |
| **Modify** | `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` | 补齐载货车停留（空闲/故障/离线）、首车未离场、空车放行、执行态等待不占锁、载货窗口预约拦截 5 组单测 |
| **Modify** | `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs` | 新增真实 TCP 双车连续入库与载货车滞留输送线格的端到端防撞集成测试 |
| **Modify** | `WcsDemoSolution/docs/progress.md`、`CLAUDE.md` | 合并后同步交付记录与最新测试数 |

---

### Task 1: 设备模拟器物理防撞互锁（`SimulationWorld` + `ConveyorSimulator`）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs:7-51`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs:45-58`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/ConveyorHandoffTests.cs`

**Interfaces:**
- Consumes: `ShuttleSimulator.Snapshot()`（已有 `DeviceStatus.IsLoaded` / `InHoist` / `Position`）
- Produces:
  - `SimulationWorld.FindLoadedShuttleAt(Position position) : ShuttleSimulator?`
  - `ConveyorSimulator` 入库 `Transfer` 拒绝码 `"CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE"`

- [ ] **Step 1: 在 `ConveyorHandoffTests.cs` 编写失败测试**

在 `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/ConveyorHandoffTests.cs` 末尾追加 4 个单测：

```csharp
    [Fact]
    public void InboundTransfer_RejectedWhenLoadedShuttleIsOnConveyor_AndSucceedsAfterShuttleLeaves()
    {
        var (_, conveyor, shuttle) = CreateWorld();

        // 1. 穿梭车先在普通库位 (1,2,1) 取货，再载货移动到输送线格 (2,1,1) 停留
        Assert.True(shuttle.HandleCommand("s-fetch-loc", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 1, column = 2 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);

        Assert.True(shuttle.HandleCommand("s-move-to-conv", DeviceCommands.MoveTo,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.True(shuttle.IsLoaded);
        Assert.Equal(ConveyorPos, shuttle.CurrentPosition);
        Assert.False(conveyor.IsLoaded);

        // 2. 载货穿梭车停在输送线格上时，入库输送必须被物理防撞互锁拒绝
        var rejected = conveyor.HandleCommand("c-in-blocked", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));
        Assert.False(rejected.Accepted);
        Assert.Equal("CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE", rejected.ErrorCode);
        Assert.Equal(DeviceState.Idle, conveyor.State);
        Assert.False(conveyor.IsLoaded);

        // 3. 载货穿梭车离开输送线格至 (2,2,1) 后，入库输送恢复受理并成功
        Assert.True(shuttle.HandleCommand("s-leave-conv", DeviceCommands.MoveTo,
            JsonSerializer.SerializeToElement(new { row = 2, column = 2 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.Equal(new Position(2, 2, 1), shuttle.CurrentPosition);

        var accepted = conveyor.HandleCommand("c-in-ok", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));
        Assert.True(accepted.Accepted);
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.True(conveyor.IsLoaded);
    }

    [Fact]
    public void InboundTransfer_AllowedWhenEmptyShuttleIsOnConveyor()
    {
        var (_, conveyor, shuttle) = CreateWorld();

        // 空载穿梭车移动到输送线格 (2,1,1) 停留
        Assert.True(shuttle.HandleCommand("s-empty-to-conv", DeviceCommands.MoveTo,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.False(shuttle.IsLoaded);
        Assert.Equal(ConveyorPos, shuttle.CurrentPosition);

        // 空载穿梭车不触发撞货拦截，入库输送应正常受理
        var result = conveyor.HandleCommand("c-in-with-empty", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));
        Assert.True(result.Accepted);
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.True(conveyor.IsLoaded);
    }

    [Fact]
    public void InboundTransfer_RejectedRightAfterShuttleFetchBeforeShuttleMovesOffConveyor()
    {
        var (_, conveyor, shuttle) = CreateWorld();

        // 第一笔入库输送并由穿梭车在输送线格完成 Fetch
        Assert.True(conveyor.HandleCommand("c-in-1", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 })).Accepted);
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);

        Assert.True(shuttle.HandleCommand("s-fetch-1", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.True(shuttle.IsLoaded);
        Assert.Equal(ConveyorPos, shuttle.CurrentPosition);
        Assert.False(conveyor.IsLoaded);

        // 此时输送线虽已空载，但刚取货的载货穿梭车尚未离开输送线格，第二笔入库必须被拒绝
        var secondInbound = conveyor.HandleCommand("c-in-2-blocked", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));
        Assert.False(secondInbound.Accepted);
        Assert.Equal("CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE", secondInbound.ErrorCode);
    }

    [Fact]
    public void OutboundTransfer_NotBlockedByShuttleOnConveyor()
    {
        var (_, conveyor, shuttle) = CreateWorld();

        // 穿梭车取货后在输送线格放货，随后停留在该格（已空载），输送线出库输送应正常执行
        Assert.True(shuttle.HandleCommand("s-fetch", DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 1, column = 2 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);

        Assert.True(shuttle.HandleCommand("s-store", DeviceCommands.Store,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.False(shuttle.IsLoaded);
        Assert.True(conveyor.IsLoaded);

        var outbound = conveyor.HandleCommand("c-out", DeviceCommands.Transfer,
            JsonSerializer.SerializeToElement(new { from = 3, to = 1 }));
        Assert.True(outbound.Accepted);
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(5)), e => e is TaskCompletedEvent);
        Assert.False(conveyor.IsLoaded);
    }
```

- [ ] **Step 2: 运行聚焦测试确认 RED 失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj --filter "FullyQualifiedName~ConveyorHandoffTests"
```
Expected: FAIL（`InboundTransfer_RejectedWhenLoadedShuttleIsOnConveyor_AndSucceedsAfterShuttleLeaves` 与 `InboundTransfer_RejectedRightAfterShuttleFetchBeforeShuttleMovesOffConveyor` 失败，因为 `conveyor.HandleCommand` 返回 `Accepted == true`）。

- [ ] **Step 3: 实现 `SimulationWorld.FindLoadedShuttleAt` 与 `ConveyorSimulator.TryPlan` 防撞校验**

1. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs`：
   - 新增字段 `private readonly Dictionary<string, ShuttleSimulator> _shuttles = new(StringComparer.Ordinal);`
   - 在 `Register(ISimulatedDevice device)` 的 `switch (device)` 中补充：
     ```csharp
     case ShuttleSimulator shuttle:
         _shuttles[shuttle.DeviceId] = shuttle;
         break;
     ```
   - 在 `FindConveyorAt` 之后新增：
     ```csharp
     /// <summary>查询是否存在载货且非轿厢内的穿梭车停留在指定坐标（先释放世界锁再采样，避免锁序反转）。</summary>
     public ShuttleSimulator? FindLoadedShuttleAt(Position position)
     {
         ShuttleSimulator[] shuttles;
         lock (_gate)
             shuttles = _shuttles.Values.ToArray();

         foreach (var shuttle in shuttles)
         {
             var status = shuttle.Snapshot();
             if (status.IsLoaded && !status.InHoist && status.Position == position)
                 return shuttle;
         }

         return null;
     }
     ```

2. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs` 的 `TryPlan`（约第 47–55 行）：
   ```csharp
        if (_world is not null)
        {
            var loaded = IsLoaded;
            if (isInbound && loaded)
                throw new CommandRejectedException("CONVEYOR_OCCUPIED", "输送线已有货物，不能重复入库输送");
            if (isInbound && _world.FindLoadedShuttleAt(CurrentPosition) is { } blockingShuttle)
                throw new CommandRejectedException(
                    "CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE",
                    $"输送线格上有载货穿梭车 {blockingShuttle.DeviceId} 停留，禁止执行入库输送");
            if (isOutbound && !loaded)
                throw new CommandRejectedException("CONVEYOR_EMPTY", "输送线无货，不能执行出库输送");
        }
   ```

- [ ] **Step 4: 运行设备模拟器全量测试验证 GREEN 通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj
```
Expected: 170/170 通过（既有 166 + 新增 4），0 失败，0 跳过。

- [ ] **Step 5: 提交 Task 1**

```powershell
git add WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/ConveyorHandoffTests.cs
git commit -m "feat(simulator): reject inbound conveyor transfer when a loaded shuttle occupies the conveyor cell"
```

---

### Task 2: WCS 空间预约持有者查询与入库双门禁（`SpaceReservationManager` + `WcsEngine`）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs:670-686`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:965-995`, `2239-2255`, `2370-2380`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`

**Interfaces:**
- Consumes: `WcsGridTopology.TryGetConveyorCoord`、`WcsGridTopology.GetShuttles`、`DeviceStateStore.TryGet`、`TaskExecutionContext`（`CurrentStage`、`StageQueue`、`ActiveMoveSession`）
- Produces:
  - `SpaceReservationManager.TryGetCellHolder(GridCoord coord, out string? deviceId) : bool`
  - `WcsEngine.HasLoadedShuttleAtConveyor(WcsGridTopology topology, string conveyorId, out string? blockingShuttleId) : bool`

- [ ] **Step 1: 在 `SpaceReservationManagerTests.cs` 与 `WcsEngineTests.cs` 编写失败测试**

1. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs` 末尾新增：

```csharp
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
```

2. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` 末尾新增 5 个单测：

```csharp
    [Fact]
    public async Task InboundTask_StaysQueuedWhileLoadedShuttleIsOnSourceConveyor_StartsAfterShuttleLeaves()
    {
        var dbName = $"wcs-loaded-shuttle-conv-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long inboundTaskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var item = await items.CreateAsync("SKU-LC-1", "防撞测试物料", "1x1");
            var order = await inbound.CreateAsync("IN-LC-1", [new OrderLineInput(item.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
            inboundTaskId = (await tasks.ListAllAsync(type: TransferTaskType.Inbound)).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // SHUTTLE-01 载货停在源输送线格 (3,1,1)，SHUTTLE-02 空载空闲可接单，CONVEYOR-01 空闲无货
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 85, IsLoaded: true));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85, IsLoaded: false));
        fake.PostWakeup("blocked-by-loaded-shuttle");
        await Task.Delay(120);

        // 入库任务必须保持 Queued，且不得向 CONVEYOR-01 下发 Transfer
        Assert.Empty(fake.SentTasks);
        using (var checkScope = sp.CreateScope())
        {
            var task = await checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>().GetByIdAsync(inboundTaskId);
            Assert.Equal(TransferTaskStatus.Queued, task!.Status);
        }

        // 即使载货穿梭车进入 Fault 或 Offline，仍物理停留在 (3,1,1)，同样不得启动入库
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Fault, new Position(3, 1, 1), 85, IsLoaded: true));
        fake.PostWakeup("blocked-by-faulted-loaded-shuttle");
        await Task.Delay(80);
        Assert.Empty(fake.SentTasks);

        fake.PushDisconnected("SHUTTLE-01", "TEST_OFFLINE");
        fake.PostWakeup("blocked-by-offline-loaded-shuttle");
        await Task.Delay(80);
        Assert.Empty(fake.SentTasks);

        // 载货穿梭车恢复并驶离输送线格至 (2,1,1) 后，入库任务应自动启动并下发 CONVEYOR-01 Transfer
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 84, IsLoaded: true));
        fake.PostWakeup("loaded-shuttle-left");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);

        var firstCmd = Assert.Single(fake.SentTasks);
        Assert.Equal("CONVEYOR-01", firstCmd.DeviceId);
        Assert.Equal(DeviceCommands.Transfer, firstCmd.Command);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task InboundTask_StartsNormallyWhenEmptyShuttleIsOnSourceConveyor()
    {
        var dbName = $"wcs-empty-shuttle-conv-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item = await items.CreateAsync("SKU-EC-1", "空车放行物料", "1x1");
            var order = await inbound.CreateAsync("IN-EC-1", [new OrderLineInput(item.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // 空载穿梭车停在源输送线格 (3,1,1)，不应阻塞入库启动
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 85, IsLoaded: false));
        fake.PostWakeup("empty-shuttle-ok");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);

        Assert.Contains(fake.SentTasks, s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task SecondInboundTask_WaitsUntilFirstLoadedShuttleLeavesConveyorCellAfterFetch()
    {
        var dbName = $"wcs-two-inbound-leave-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item1 = await items.CreateAsync("SKU-TL-1", "物料1", "1x1");
            var item2 = await items.CreateAsync("SKU-TL-2", "物料2", "1x1");
            var order = await inbound.CreateAsync("IN-TL-2", [new OrderLineInput(item1.Id, 5), new OrderLineInput(item2.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85));
        fake.PostWakeup("start");

        // 1. 驱动首单完成 Conveyor.Transfer -> Shuttle MoveTo(3,1,1) -> Fetch，但不执行首车离开 (3,1,1) 的 MoveTo
        var handled = 0;
        var fetchDone = false;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !fetchDone)
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (devId == "CONVEYOR-01")
                {
                    fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: true));
                    fake.PushCompleted(devId, corr);
                    continue;
                }

                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                var row = json.TryGetProperty("row", out var r) ? r.GetInt32() : 3;
                var col = json.TryGetProperty("column", out var c) ? c.GetInt32() : 1;
                if (cmd == DeviceCommands.Fetch)
                {
                    fetchDone = true;
                    fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 84, IsLoaded: true));
                    fake.PushCompleted(devId, corr);
                    break;
                }

                fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, new Position(row, col, 1), 84, IsLoaded: false));
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.True(fetchDone);
        // 等待首车收到离开 (3,1,1) 的第一步 MoveTo，但尚未完成（首车仍在 (3,1,1) 载货）
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && handled >= fake.SentTasks.Count)
            await Task.Delay(20);

        await Task.Delay(120);
        // 首车仍载货停在 (3,1,1) 期间，CONVEYOR-01 绝不可下发第二条入库输送
        Assert.Equal(1, fake.SentTasks.Count(s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer));

        // 2. 完成首车离开 (3,1,1) 的第一步 MoveTo，上报新坐标离开输送线格
        var leaveStep = fake.SentTasks[handled++];
        Assert.Equal(DeviceCommands.MoveTo, leaveStep.Command);
        var leaveJson = System.Text.Json.JsonSerializer.SerializeToElement(leaveStep.Args);
        var nextRow = leaveJson.GetProperty("row").GetInt32();
        var nextCol = leaveJson.GetProperty("column").GetInt32();
        Assert.NotEqual((3, 1), (nextRow, nextCol));
        fake.PushAccepted(leaveStep.DeviceId, leaveStep.CorrelationId);
        fake.PushStatus(new DeviceStatus(leaveStep.DeviceId, DeviceType.Shuttle, DeviceState.Idle, new Position(nextRow, nextCol, 1), 83, IsLoaded: true));
        fake.PushCompleted(leaveStep.DeviceId, leaveStep.CorrelationId);

        // 3. 首车载货离开后，第二笔入库立即启动并下发第二条 CONVEYOR-01 Transfer
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count(s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer) < 2)
            await Task.Delay(20);

        Assert.Equal(2, fake.SentTasks.Count(s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer));
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ExecutingInboundStage_WaitsWithoutAcquiringConveyorPortLockWhenLoadedShuttleIsOnConveyor()
    {
        var dbName = $"wcs-exec-inbound-wait-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        string taskNo;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var item = await items.CreateAsync("SKU-EW-1", "执行态等待物料", "1x1");
            var order = await inbound.CreateAsync("IN-EW-1", [new OrderLineInput(item.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
            var task = (await tasks.ListAllAsync(type: TransferTaskType.Inbound)).Single();
            task.Start();
            await uow.SaveChangesAsync();
            taskId = task.Id;
            taskNo = task.TaskNo;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        await engine.StartAsync(CancellationToken.None);

        // 先让引擎初始化拓扑并上报设备状态，SHUTTLE-01 载货停在输送线格 (3,1,1)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 85, IsLoaded: true));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85, IsLoaded: false));
        fake.PostWakeup("init-executing-inbound");
        await Task.Delay(150);

        // 执行态恢复的入库任务首阶段为 ConveyorTransferStage(IsInbound=true)：
        // 必须等待载货车离开，不得下发 Transfer，且不得提前占用 ConveyorPort 锁（防止死锁）
        Assert.Empty(fake.SentTasks);
        Assert.False(reservations.IsConveyorPortOccupied("CONVEYOR-01"));
        Assert.Contains(notifier.WaitingEvents, w => w.TaskId == taskId && w.TaskNo == taskNo);

        // 载货车驶离 (3,1,1) 后，入库阶段立即自动推进并下发 Transfer
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 84, IsLoaded: true));
        fake.PostWakeup("unblock-executing-inbound");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);

        Assert.Contains(fake.SentTasks, s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task InboundTask_StaysQueuedWhenLoadedShuttleHoldsConveyorCellWindowReservation()
    {
        var dbName = $"wcs-window-loaded-conv-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item = await items.CreateAsync("SKU-WL-1", "窗口防撞物料", "1x1");
            var order = await inbound.CreateAsync("IN-WL-1", [new OrderLineInput(item.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        await engine.StartAsync(CancellationToken.None);

        // SHUTTLE-01 载货位于相邻格 (2,1,1)，但已持有进入输送线格 (3,1,1) 的前瞻窗口预约
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85, IsLoaded: true));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85, IsLoaded: false));
        Assert.True(reservations.TryAcquireMoveWindow(
            "SHUTTLE-01", 999, [new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1), new WcsDemo.Wcs.Topology.GridCoord(1, 3, 1)], windowAhead: 2, out _));

        fake.PostWakeup("blocked-by-loaded-window");
        await Task.Delay(120);
        Assert.Empty(fake.SentTasks);

        // 释放窗口预约后，入库任务立即启动
        reservations.ReleaseUnusedWindow("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1));
        fake.PostWakeup("window-released");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);

        Assert.Contains(fake.SentTasks, s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer);
        await engine.StopAsync(CancellationToken.None);
    }
```

- [ ] **Step 2: 运行聚焦测试确认 RED 失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~TryGetCellHolder|FullyQualifiedName~LoadedShuttle|FullyQualifiedName~FirstLoadedShuttleLeavesConveyorCell"
```
Expected: 编译失败（`SpaceReservationManager` 尚未定义 `TryGetCellHolder`）。

- [ ] **Step 3: 实现 `SpaceReservationManager.TryGetCellHolder` 与 `WcsEngine` 双门禁**

1. 修改 `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs`，在 `GetPhysicalCellsByOthers` 之后新增：

```csharp
    /// <summary>查询当前占用或前瞻预约指定格坐标的设备编号（无占用返回 false）。</summary>
    public bool TryGetCellHolder(GridCoord coord, out string? deviceId)
    {
        var key = ReservationResourceKey.Cell(coord);
        lock (_gate)
        {
            if (_reservations.TryGetValue(key, out var entry))
            {
                deviceId = entry.DeviceId;
                return true;
            }

            deviceId = null;
            return false;
        }
    }
```

2. 修改 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`：
   - **门禁 2（`ProcessCurrentStageAsync` 中 `case ConveyorTransferStage conveyor:`，紧接 `if (conveyor.IsInbound && state.IsLoaded)` 之后、`TryAcquireConveyorPort` 之前）**：
     ```csharp
                if (conveyor.IsInbound
                    && _topology is not null
                    && HasLoadedShuttleAtConveyor(_topology, conveyor.ConveyorId, out var blockingShuttleId))
                {
                    await RecordWaitingAsync(
                        ctx,
                        conveyor.ConveyorId,
                        $"LoadedShuttleAtConveyor({conveyor.ConveyorId}:{blockingShuttleId})",
                        now,
                        ct);
                    return;
                }
     ```
   - **门禁 1a（`DispatchQueuedTasksAsync` 第 2241–2253 行，新入库任务选车前检查）**：
     ```csharp
                        var conveyorBusyOrUnavailable = claimedInboundConveyors.Contains(inboundSourceConveyorId)
                            || _reservations.IsConveyorPortOccupied(inboundSourceConveyorId, excludeTaskId: task.Id)
                            || convState is null
                            || !convState.IsConnected
                            || convState.State is DeviceRunState.Fault or DeviceRunState.Offline or DeviceRunState.Busy
                            || convState.IsLoaded
                            || HasLoadedShuttleAtConveyor(topology, inboundSourceConveyorId, out _)
                            || _activeTasks.Values.Any(c =>
                                c.HasInFlightForDevice(inboundSourceConveyorId)
                                || string.Equals(c.HeldConveyorId, inboundSourceConveyorId, StringComparison.OrdinalIgnoreCase));
     ```
   - **门禁 1b（`DispatchQueuedTasksAsync` 第 2376 行，`if (stages is null)` 之后、`if (pendingActiveIdleCancel is not null)` 之前，覆盖重发/已绑定原车的入库任务且绝不误抢占闲时补电或中断充电）**：
     ```csharp
                if (stages.Count > 0
                    && stages[0] is ConveyorTransferStage { IsInbound: true } firstInboundConveyor
                    && HasLoadedShuttleAtConveyor(topology, firstInboundConveyor.ConveyorId, out _))
                {
                    continue;
                }
     ```
   - **新增统一判定方法 `HasLoadedShuttleAtConveyor`**：
     ```csharp
    /// <summary>
    /// 判断指定输送线格上是否存在正在停留或正驶入的载货穿梭车：
    /// 1) 任意载货且非轿厢内穿梭车当前位置位于该输送线格（覆盖 Idle / Busy / Fault / Offline）；
    /// 2) 活跃任务穿梭车位于该输送线格且即将/正在执行载货阶段（覆盖 Fetch 完成报文先于 StatusReport 的竞态窗口），
    ///    或其载货移动会话的当前格/下一格即为该输送线格；
    /// 3) 该输送线格的 Cell 预约（Physical 或前瞻 Window）由载货穿梭车持有。
    /// </summary>
    private bool HasLoadedShuttleAtConveyor(
        WcsGridTopology topology,
        string conveyorId,
        out string? blockingShuttleId)
    {
        blockingShuttleId = null;
        if (!topology.TryGetConveyorCoord(conveyorId, out var conveyorCoord))
            return false;

        foreach (var shuttle in topology.GetShuttles())
        {
            var st = _stateStore.TryGet(shuttle.DeviceId);
            if (st is { Kind: DeviceKind.Shuttle, IsLoaded: true, InHoist: false }
                && st.Position == conveyorCoord)
            {
                blockingShuttleId = st.DeviceId;
                return true;
            }
        }

        foreach (var ctx in _activeTasks.Values)
        {
            var st = _stateStore.TryGet(ctx.AssignedShuttleId);
            if (st is { Kind: DeviceKind.Shuttle, InHoist: false } && st.Position == conveyorCoord)
            {
                var nextStage = ctx.CurrentStage
                    ?? (ctx.StageQueue.TryPeek(out var queuedStage) ? queuedStage : null);
                var isLoadedStage = nextStage is ShuttleMoveStage { IsLoaded: true }
                    or HoistTransferStage { IsLoaded: true }
                    or ShuttleForkStage { IsFetch: false };
                if (isLoadedStage)
                {
                    blockingShuttleId = ctx.AssignedShuttleId;
                    return true;
                }
            }

            if (ctx.ActiveMoveSession is { IsLoaded: true, RemainingPath.Count: >= 2 } session
                && (session.RemainingPath[0] == conveyorCoord || session.RemainingPath[1] == conveyorCoord))
            {
                blockingShuttleId = ctx.AssignedShuttleId;
                return true;
            }
        }

        if (_reservations.TryGetCellHolder(conveyorCoord, out var holderId)
            && !string.IsNullOrWhiteSpace(holderId))
        {
            var holderState = _stateStore.TryGet(holderId);
            if (holderState is { Kind: DeviceKind.Shuttle, IsLoaded: true, InHoist: false })
            {
                blockingShuttleId = holderState.DeviceId;
                return true;
            }
        }

        return false;
    }
     ```

- [ ] **Step 4: 运行 `WcsDemo.Wcs.Tests` 全量测试验证 GREEN 通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj
```
Expected: 135/135 通过（既有 129 + 新增 6），0 失败，0 跳过（含既有 `TwoQueuedInboundTasks_DoNotDoubleDispatchSharedConveyor` 全绿）。

- [ ] **Step 5: 提交 Task 2**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs
git commit -m "fix(wcs): block inbound task start and conveyor transfer while a loaded shuttle occupies the conveyor cell"
```

---

### Task 3: 真实 TCP 端到端集成测试、全量回归与文档同步

**Files:**
- Modify: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`
- Modify: `WcsDemoSolution/docs/progress.md`（合并后）
- Modify: `CLAUDE.md`（合并后）

**Interfaces:**
- Consumes: Task 1 模拟器物理互锁与 Task 2 WCS 双门禁
- Produces: 真实 TCP `WcsEngine + DeviceSimulator` 端到端验证用例、全量回归验证与同步文档

- [ ] **Step 1: 在 `WcsSimulatorEndToEndTests.cs` 新增真实 TCP 端到端集成测试**

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs` 末尾新增用例：双穿梭车共享 `CONVEYOR-01` 连续下发两笔入库，验证全程零 `CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE` / `CONVEYOR_OCCUPIED` 失败步骤，且两张入库单均成功 `Completed`；以及单车真实载货停留在 `CONVEYOR-01` 时入库任务保持等待直至载货车驶离后自动完成：

```csharp
    [Fact]
    public async Task RealTcp_TwoShuttlesSequentialInboundOnSharedConveyor_WaitsForLoadedShuttleToLeaveWithoutCollision()
    {
        var baseDraft = CreateStandardDraft(shuttleBattery: 90);
        var extraPort = AllocateDistinctPorts(1)[0];
        var twoShuttleDraft = baseDraft with
        {
            Devices =
            [
                .. baseDraft.Devices,
                new LayoutDeviceDraft("SHUTTLE-02", DeviceKind.Shuttle, extraPort, 3, 4, 1, 90),
            ],
        };

        await using var harness = await E2EHarness.StartAsync(
            twoShuttleDraft,
            travelSecondsPerCell: 0.08);

        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item1 = await items.CreateAsync("SKU-E2E-COLL-1", "连续入库物料1", "1x1");
            var item2 = await items.CreateAsync("SKU-E2E-COLL-2", "连续入库物料2", "1x1");
            var order = await inbound.CreateAsync("IN-E2E-COLL-2",
            [
                new OrderLineInput(item1.Id, 5),
                new OrderLineInput(item2.Id, 5),
            ]);
            await inbound.ReceiveAsync(order.OrderNo, "e2e");
        }

        harness.Engine.NotifyWakeup("two-inbound-collision-guard");

        await harness.WaitUntilAsync(async sp =>
        {
            var inbound = sp.GetRequiredService<IInboundService>();
            var order = await inbound.GetByNoAsync("IN-E2E-COLL-2");
            return order?.Status == InboundOrderStatus.Completed;
        }, timeout: TimeSpan.FromSeconds(20));

        using (var verifyScope = harness.Services.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var allTasks = await tasks.ListAllAsync(type: TransferTaskType.Inbound);
            Assert.Equal(2, allTasks.Count);
            Assert.All(allTasks, t => Assert.Equal(TransferTaskStatus.Completed, t.Status));

            foreach (var t in allTasks)
            {
                var taskSteps = await steps.ListByTaskAsync(t.Id);
                Assert.DoesNotContain(taskSteps, s => s.Status == TaskStepStatus.Failed);
            }
        }
    }
```

- [ ] **Step 2: 运行新增 E2E 测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~RealTcp_TwoShuttlesSequentialInboundOnSharedConveyor_WaitsForLoadedShuttleToLeaveWithoutCollision"
```
Expected: 1/1 通过，0 失败。

- [ ] **Step 3: 提交 Task 3 测试**

```powershell
git add WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs
git commit -m "test(wcs): add real TCP e2e test for sequential inbound loaded-shuttle conveyor guard"
```

- [ ] **Step 4: 全量编译与后端 7 个测试项目全绿回归**

Run (PowerShell):
```powershell
dotnet build WcsDemoSolution/WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
```
Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/WcsDemoSolution.slnx --no-build
```
Expected: 0 错误，0 警告；全量后端 **722/722 通过**（`Contracts` 33、`Domain` 172、`Infrastructure` 51、`Wms` 116、`Wcs` 136、`WebApi` 44、`DeviceSimulator` 170；0 失败，0 跳过）。

- [ ] **Step 5: 合并至 `main` 后同步 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md`**

```powershell
git add CLAUDE.md WcsDemoSolution/docs/progress.md
git commit -m "docs: record inbound conveyor loaded-shuttle collision guard fix"
```
