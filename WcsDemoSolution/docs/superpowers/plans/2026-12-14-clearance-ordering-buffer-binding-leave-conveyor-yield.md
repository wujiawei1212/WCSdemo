# 清障恢复串行化、缓冲位精确绑定、出库驶离输送线与空闲车自动让道实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 一次闭环解决实测发现的 4 项核心调度与可视化缺陷：① 清障任务由外到里串行执行、恢复任务由里到外串行执行且不被外层待恢复空库位误拦；② 修复多缓冲位暂存状态在恢复后错位更新的根因（后端暴露 `BufferPosition.Id` + 前端按 ID 精确绑定）；③ 出库任务完成后穿梭车自动驶离输送线至保证输送线与充电桩可达的安全待命格；④ 刚触发路径冲突等待时即刻识别挡路的空闲无载货无任务穿梭车并生成让道任务（保护输送线、充电桩与提升机进出通道），同时保持冲突等待超时正常计时，若让道车异常无法移动则超时重试达上限后按原方案失败转人工介入。

**Architecture:** 全部 4 项改动严格保持**零数据库迁移**（`TransferTask.Type` 已为 `varchar(32)` 字符串列，新增 `LeaveConveyor` / `Yield` 无需 EF 迁移；`LayoutBufferDraft` 追加可选 `Id` 仅扩展读模型）、**零新外部依赖**与**依赖仅向内侧指向**的架构红线：
1. **缓冲位主键透传与前端精确绑定（问题 2）**：`LayoutBufferDraft` 追加可选 `long? Id = null`，`LayoutService` 发布/查询/回滚均填充真实 `BufferPosition.Id`；前端 `toLayoutDraftDto` 在发布/导出时剥离 `id` 保持 v1 Schema 纯净，`LiveMonitorView.vue` 将 `container.stagingBufferId` 直接按 `buffer.id` 1:1 映射，根除取模移位错乱。
2. **清障/恢复严格串行门禁与待恢复空位豁免（问题 1）**：`RelocationService` 在事务内按序落库确保子任务 `Id` 严格单调（清障由外到里、恢复由里到外）；`WcsEngine.DispatchQueuedTasksAsync` 对同父任务同类型（`Clearance` / `Restore`）的前序子任务强制校验全部 `Completed` 后才放行下一子任务；`LoadBlockedCargoCellsAsync` 排除尚未启动的 `Queued` 恢复任务目标空库位，防止外层预锁空位阻塞内层恢复载货车。
3. **统一安全停靠与让道连通性评估器（问题 3 + 问题 4 核心算法）**：新增 `WcsDemo.Wcs.Routing.StandbyAndYieldEvaluator`，沿用 `ChargingStandbyEvaluator` 经验证的图连通性硬底线与三级优选框架，提供 `SelectSafeConveyorStandbyCoord`（保护本层全部输送线与充电桩可达）与 `SelectSafeYieldCoord`（让出被堵车路径，严禁停入提升机井道/等候格/输送线/充电桩，且保护本层输送线、充电桩与提升机进出连通性）。
4. **WCS 辅助任务闭环（问题 3 + 问题 4 引擎接入）**：新增 `TransferTaskType.LeaveConveyor` 与 `TransferTaskType.Yield`，接入 `TransferTaskOrchestrator`、`WmsTaskCompletionCallback`、前端类型/标签，并在 `WcsEngine` 落地出库后自动离输送线评估（兼容自动确认与手动 `WaitingPickup`）及**刚触发冲突等待时即刻触发空闲无载货无任务穿梭车让道**机制（保持等待计时与改道超限失败语义不变，含防重刷、防级联、防死循环兜底）。

**Tech Stack:** .NET 10 / C#（`WcsDemo.Domain`、`WcsDemo.Wms`、`WcsDemo.Wcs`、xUnit）、Vue 3 + TypeScript + Vitest（`WcsDemo.Web`）。

**Spec:** 严格遵循主设计文档 `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md` 及 `WcsDemoSolution/docs/progress.md` 第 78 行延后技术债说明（缓冲位 ID 精确映射）与阶段 10.6 连通性评估原则。

---

## 问题评估与根因审查报告

### 问题 1：清障并发堵路口与恢复并发逆序风险

- **现状与根因**：
  1. `ReachabilityService.TryPlanRecursive` 已严格按「由外到里」生成 `clearanceSteps`（每次取 `chain[0]`），`RelocationService.TryTriggerRestoreAsync` 已严格按「由里到外（LIFO）」生成恢复任务；但 `ScheduleClearanceAsync` 与 `TryTriggerRestoreAsync` 会一次性把所有子任务置为 `Queued`，`WcsEngine.DispatchQueuedTasksAsync` 将它们全部视为可并发调度，导致多台穿梭车同时开往同一巷道口争抢入口并堵死路径（且恢复时若外层车先放货会直接封死里层车的载货通路）。
  2. **隐蔽连带缺陷（审查找出）**：`RelocationService.TryTriggerRestoreAsync` 会一次性对全部待恢复原库位执行 `origLoc.Lock()`（防止他单抢占），而 `WcsEngine.LoadBlockedCargoCellsAsync` 将全部 `LocationStatus.Locked` 纳入 `blockedCargo`；在严格「由里到外」串行恢复时，外层库位虽物理无货却已处于 `Locked`，会导致里层恢复任务的载货车被 `RoutePlanner` 误判为「路径被货物阻挡（`NO_ROUTE`）」。
- **方案评估**：
  - 保持 WMS 一次性创建全部清障/恢复子任务（保留 `TasksView` 任务时间线可见性与 `origLoc.Lock()` 防他单抢占保护），在事务内逐条 `SaveChangesAsync` 锁定严格递增 `Id`。
  - 在 `WcsEngine.DispatchQueuedTasksAsync` 增加同父任务同类型（`Clearance` / `Restore`）的前序完成门禁：存在任意 `sibling.Id < task.Id` 非 `Completed`（或仍在 `_activeTasks`）时保持 `Queued` 不派车；前序 `Failed` 时后序自动挂起不抢跑。
  - 在 `WcsEngine.LoadBlockedCargoCellsAsync` 中排除**尚未执行（`Status == Queued` 且不在 `_activeTasks`）的 `Restore` 任务目标库位**，确保外层待恢复空库位不阻挡里层恢复载货车，同时不影响其他入库/移库锁位语义。

### 问题 2：恢复任务缓冲位暂存状态错位更新（根因已查明）

- **根因查明**：
  1. **后端落库与任务绑定无错**：核查 `ReachabilityService.TryPlanRecursive`、`RelocationService.ScheduleClearanceAsync`、`WmsTaskCompletionCallback.HandleClearanceCompletedAsync`、`RelocationService.TryTriggerRestoreAsync` 与 `HandleRestoreCompletedAsync`——`MoveOrderLine`、`Container.StagingBufferId`、`TransferTask.SourceCode/TargetCode` 均严格按各自 `BufferPosition.Id` 绑定并准确清空，后端数据完全一致。
  2. **真正缺陷位于布局 DTO 缺失主键与监控大屏取模映射**（对应 `progress.md` 第 78 行历史技术债）：
     - `LayoutBufferDraft`（`LayoutModels.cs:31`）未返回数据库主键 `BufferPosition.Id`；
     - `LiveMonitorView.vue:122-149` 被迫将当前仍有暂存货物的 `stagedByBufferCount.keys()` 排序后，按 `idx % layerBuffers.length` 映射至界面缓冲位！
     - **精确复现链路**：库位 1 清障至缓冲位 1（`id=10`）、库位 2 清障至缓冲位 2（`id=11`）时，`sortedBufferIds = [10, 11]`，索引 `0 -> 缓冲位 1`、`1 -> 缓冲位 2`；当**缓冲位 1 恢复到库位 1** 后，仅剩 `id=11` 处于 `Staged`，`sortedBufferIds` 缩水为 `[11]`，索引变成 `0 -> 0 % 2 = 0`，界面把缓冲位 2 的暂存徽标渲染到了**缓冲位 1**，导致**缓冲位 2** 的暂存徽标消失！待**缓冲位 2 恢复到库位 2** 后，`stagedByBufferCount` 清空，**缓冲位 1** 的暂存徽标才消失——与用户实测现象 100% 吻合！
- **方案评估**：
  - 后端 `LayoutBufferDraft` 增加可选参数 `long? Id = null`（零破坏兼容既有草稿请求与单测），`LayoutService.PublishAsync` 与 `BuildPublishedView` 均输出数据库真实 `BufferPosition.Id`。
  - 前端 `LayoutBufferDto` 增加 `id?: number | null`，`toLayoutDraftDto` 在发布/导出草稿时剥离 `id`；`LiveMonitorView.vue` 按 `buffer.id === container.stagingBufferId` 精确 1:1 绑定缓冲位叠加层。

### 问题 3：出库完成后穿梭车自动驶离输送线

- **方案评估（独立 `LeaveConveyor` 任务 vs 嵌入 `Outbound` 阶段）**：
  - 采用独立辅助任务 `TransferTaskType.LeaveConveyor`（与 `LeaveCharger` 同构），原因：
    1. 同时兼容 `AutoConfirmOutboundPickup = true`（自动确认）与 `false`（人工搬离 `WaitingPickup`）：出库单与人工接货引导零延迟，不因无临时待命格而卡死或回滚已出库库存；
    2. 在 `TickAsync` 中位于 `DispatchQueuedTasksAsync` 与 `EvaluateBatteryPoliciesAsync` 之后触发：若紧接着有 `Restore` / 下一票业务任务或低电量 `Charge` 任务，穿梭车直接接单驶离，不产生多余折返；若无其他任务接管，立即生成 `LeaveConveyor`（优先级 `65`）驶离输送线；
    3. 目的地经 `StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord` 选型，校验从当前输送线空载可达，并确保停靠后本层全部输送线与充电桩对外可达（不封死割点、不占提升机唯一等候格、优先空缓冲位与过道）。

### 问题 4：刚触发冲突等待即刻识别挡路空闲无载货穿梭车并自动让道（等待超时正常计时兜底）

- **关键边界与防死循环评估**：
  1. **即刻触发时机**：在 `AdvanceShuttleMoveTowardAsync` 进入冲突等待（初始寻路受阻或 `TryAcquireMoveWindow` 冲突）并调用 `RecordWaitingAsync` 后，**立即**探测挡住路径的首个障碍物，而不再空等 `waitTimeoutSeconds * rerouteLimit`；同层接近提升机等候格（复用 `AdvanceShuttleMoveTowardAsync`）以及提升机目标层出梯格受阻（`TryAcquireTargetExitForHoistAsync`）同样即时受惠。
  2. **阻塞源识别**：沿 `ActiveMoveSession.RemainingPath.Skip(1)`（无会话时回退静态最短路）定位首个被他车占用的网格及其持有者 `blockerId`。
  3. **让道车资格红线**：必须同时满足——布局内真实穿梭车、在线已上报、同层、`State == Idle`、`IsLoaded == false`、`InHoist == false`、不在 `_activeTasks`、在 `SpaceReservationManager` 中不持有移动前瞻窗口（`!HasWindowReservation(blockerId)`，避免误判模拟移动中的在途车）、且数据库中无归属该车的 `Queued`/`Executing` 任务；载货车、作业中、充电中、故障/离线或未知占位均不触发让道。
  4. **冲突等待计时器保持正常推进（核心容错）**：生成 `Yield` 任务后，**绝不暂停、绝不重置 `ctx.ResourceWaitSince`**，原任务继续按既有周期计时：
     - 正常情况：让道车在同拍 `DispatchQueuedTasksAsync` 立即启动并在数秒内移出路径，被堵车瞬间恢复行驶，无需等到等待超时；
     - 异常兜底：若让道车因故障、离线、步骤超时或路径受阻无法移走，原任务的冲突等待计时器正常走到 `waitTimeoutSeconds` 触发改道尝试，重试失败达 `rerouteLimit` 后严格按原有方案以 `REROUTE_LIMIT_EXCEEDED` 失败转人工介入。
  5. **目标格被占保护升级（审查找出的隐藏死等点）**：`WcsEngine.cs:2033-2043` 原先对「目标格被他车物理占用」一律重置计时器且不计 `RerouteFailureCount`，若挡在目标格上的空闲车因异常无法完成让道会导致永久死等；需区分持有者——仅当目标格持有者是正常作业中的非空闲车（且非让道失败车）时保持等待保护；若是空闲无任务车或本次已让道失败的挡路车，允许正常累计改道失败直至达上限失败转人工介入。
  6. **让道目的地安全红线**：
     - 严禁停在被堵车待行驶路径（`blockedTaskPathCells`）、`HoistAccess`、**任意提升机外侧等候/出梯格（`GetHoistWaitingCells`）**、`Conveyor`、`ChargingStation` 或他车占用格；
     - 必须由挡路车空载避开被堵车与动态占位可达；
     - 模拟停靠后，本层全部输送线、充电桩与提升机进出通道不得被封死；
     - 优先选择能让被堵车直接打通整条目标路径（`unblocksFullPath`）的同层最近安全格（空缓冲位 > 过道 > 空库位 > 兜底有货库位）。
  7. **防重刷与防级联**：`Yield` 任务自身禁止触发二级让道；单任务最多触发 `MaxYieldTriggersPerTask = 3` 次让道；通过 `ActiveYieldTaskId` 防止等待期间每 200ms 重复建单，通过 `FailedYieldBlockerIds` 防止同一挡路车让道失败后无限重刷，通过 `LastYieldProbeAt`（1s 节流）避免无安全格时高频跑图查询；被堵车成功前进一步后清空本次让道状态。

---

## Global Constraints

- **零数据库迁移**：严禁修改数据库表结构或新增 EF Core 迁移；`dotnet ef migrations has-pending-model-changes --no-build` 必须通过。
- **架构依赖方向**：`WcsDemo.Domain` / `WcsDemo.Contracts` 零外部项目依赖；`WcsDemo.Wms` 与 `WcsDemo.Wcs` 仅依赖内侧项目。
- **向后兼容**：`LayoutBufferDraft.Id` 为可选尾参（默认 `null`）；`ChargingStandbyEvaluator.SelectSafeStandbyCoord` 既有签名与行为保持 100% 兼容；前端布局 JSON 导入导出 v1 格式不写入数据库 `id`。
- **中文规范**：所有代码注释、任务事件文案、告警日志与前端展示标签均使用简体中文。
- **Windows / PowerShell 5.1 构建测试规范**：命令串联使用 `;`（禁止 `&&`）；沙箱内 `dotnet build` 附带 `-p:UseSharedCompilation=false -m:1`；`dotnet test` 使用 `BypassSandbox: true`。

---

## File Structure

| 操作 | 文件路径 | 职责 |
| :--- | :--- | :--- |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Wms/Services/LayoutModels.cs` | `LayoutBufferDraft` 追加可选 `long? Id = null` |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Wms/Services/LayoutService.cs` | `PublishAsync` 与 `BuildPublishedView` 映射真实 `BufferPosition.Id` |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Web/src/types/layout.ts` | `LayoutBufferDto` 增加 `id?: number \| null` |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Web/src/api/layouts.ts` | `toLayoutDraftDto` 剥离 `id`，`fromPublishedLayoutDto` 保留 `id` |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue` | 按 `buffer.id === container.stagingBufferId` 精确渲染暂存徽标 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Wms/Services/RelocationService.cs` | 事务内逐条保存清障/恢复子任务，保证 `Id` 严格递增反映由外到里 / 由里到外顺序 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskType.cs` | 新增 `LeaveConveyor`、`Yield` 枚举值 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Wms/Services/WmsTaskCompletionCallback.cs` | 辅助任务完成回调跳过 `LeaveConveyor` 与 `Yield` |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs` | 支持 `LeaveConveyor` / `Yield` 定向选车、阶段拆解与重启恢复 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts` | `TransferTaskType` 补充 `'LeaveConveyor' \| 'Yield'` |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Web/src/utils/formatters.ts` | `TASK_TYPE_META` 补充「驶离输送线」「空闲让道」中文标签 |
| **Create** | `WcsDemoSolution/src/WcsDemo.Wcs/Routing/StandbyAndYieldEvaluator.cs` | 出库离输送线安全待命格评估与空闲车让道目标格安全评估（保护输送线、充电桩与提升机通道） |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs` | 新增 `HasWindowReservation(string deviceId)`，区分静止空闲车与持移动前瞻窗口的在途车 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs` | `TaskExecutionContext` 增加让道跟踪字段（`YieldTriggerCount`、`ActiveYieldTaskId`、`ActiveYieldShuttleId`、`FailedYieldBlockerIds`、`LastYieldProbeAt`） |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs` | 落地清障/恢复串行派单门禁、待恢复空库位免误拦、出库后 `LeaveConveyor` 调度、刚触发冲突等待即刻生成空闲车 `Yield` 调度与超时失败兜底 |
| **Create** | `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/StandbyAndYieldEvaluatorTests.cs` | 离输送线与让道安全评估算法全场景单元测试 |
| **Modify** | `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs` | 补充 `HasWindowReservation` 单元测试 |
| **Modify** | `WcsDemoSolution/tests/WcsDemo.Wms.Tests/LayoutAndSettingsServiceTests.cs` | 验证布局发布/查询/回滚返回真实缓冲位主键 `Id` |
| **Modify** | `WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs` | 验证双库位双缓冲位清障与顺序恢复的数据库精确绑定及严格 `Id` 序 |
| **Modify** | `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TransferTaskOrchestratorTests.cs` | 验证 `LeaveConveyor` / `Yield` 选车、建阶段与同层限制 |
| **Modify** | `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` | 补齐清障串行、恢复串行、出库离输送线、改道超限空闲车让道与非空闲障碍失败单测 |
| **Modify** | `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs` | 补齐真实 TCP 出库离输送线、多级串行清障恢复及空闲车让道端到端测试 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/layouts.spec.ts` | 验证缓冲位 `id` 透传与发布/导出剥离 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/formatters.spec.ts` | 验证 `LeaveConveyor` / `Yield` 标签格式化 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LiveMonitorView.spec.ts` | 精确复现双缓冲位依次恢复不串扰的回归单测 |
| **Modify** | `WcsDemoSolution/docs/progress.md`、`CLAUDE.md` | 合并收尾时同步交付摘要与最新全量测试数 |

---

### Task 1: 缓冲位主键透传与监控大屏精确按 ID 绑定暂存状态（修复问题 2）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/LayoutModels.cs:30-37`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/LayoutService.cs:150-163,322-335`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/layout.ts:48-56`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/api/layouts.ts:24-51`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue:93-153`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/LayoutAndSettingsServiceTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/layouts.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LiveMonitorView.spec.ts`

**Interfaces:**
- Consumes: `BufferPosition.Id`（既有领域实体自增主键）、`ContainerView.StagingBufferId`
- Produces:
  - `LayoutBufferDraft(string Code, int Layer, int Row, int Column, int Capacity, long? Id = null)`
  - `LayoutBufferDto.id?: number | null`（由 `/api/v1/layouts/current`、`/publish`、`/rollback/{v}`、`/versions/{v}` 返回；`toLayoutDraftDto` 剥离）

- [ ] **Step 1: 在后端 `LayoutAndSettingsServiceTests.cs` 与 `RelocationAndCallbackTests.cs` 编写失败测试**

在 `WcsDemoSolution/tests/WcsDemo.Wms.Tests/LayoutAndSettingsServiceTests.cs` 末尾追加测试：

```csharp
    [Fact]
    public async Task PublishGetAndRollback_ReturnPersistedBufferIds()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var service = CreateLayoutService(ctx);

        var draft = CreateValidDraft(
            buffers:
            [
                new LayoutBufferDraft("BUF-1", 1, 2, 1, 1),
                new LayoutBufferDraft("BUF-2", 1, 2, 2, 1),
            ]);

        var published = await service.PublishAsync(draft, "admin");
        var current = await service.GetCurrentLayoutAsync();
        var version1 = await service.GetVersionAsync(1);
        var rolledBack = await service.RollbackAsync(1, "admin");

        Assert.NotNull(current);
        Assert.NotNull(version1);
        foreach (var view in new[] { published, current!, version1!, rolledBack })
        {
            Assert.Equal(2, view.Buffers.Count);
            Assert.All(view.Buffers, b => Assert.True(b.Id is > 0));
            Assert.Equal(2, view.Buffers.Select(b => b.Id!.Value).Distinct().Count());
        }

        var dbBuffers = await ctx.Layouts.ListBufferPositionsAsync(
            (await ctx.Layouts.GetCurrentVersionAsync(published.WarehouseId))!.Id);
        var expectedByCode = dbBuffers.ToDictionary(b => b.Code, b => b.Id);
        Assert.Equal(expectedByCode["BUF-1"], current!.Buffers.Single(b => b.Code == "BUF-1").Id);
        Assert.Equal(expectedByCode["BUF-2"], current.Buffers.Single(b => b.Code == "BUF-2").Id);
    }
```

（注：若 `CreateValidDraft` 辅助方法参数名略有差异，实施者须先查阅 `LayoutAndSettingsServiceTests.cs` 中既有辅助方法签名并传入含两个同层 `Buffer` 格与 `LayoutBufferDraft` 的合法草稿。）

在 `WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs` 末尾追加回归测试，验证两库位清障到两缓冲位后依次恢复，彼此 `StagingBufferId` 精确独立不串扰：

```csharp
    [Fact]
    public async Task TwoBuffersRestoreSequentially_UpdatesOnlyMatchingContainerStagingBufferId()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 2);
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var loc24 = (await ctx.Locations.GetByCodeAsync("R2-C04-L01"))!;

        var (_, cOuter) = await SeedOccupiedAsync(ctx, loc22, "CTN-OUTER");
        var (_, cInner) = await SeedOccupiedAsync(ctx, loc23, "CTN-INNER");
        var (_, cTarget) = await SeedOccupiedAsync(ctx, loc24, "CTN-TARGET");

        var (reachability, relocation, callback) = CreateServices(ctx);
        var plan = await reachability.PlanForInboundOrOutboundAsync(loc24);
        Assert.Equal(2, plan.ClearanceSteps.Count);

        var parentTask = new TransferTask("TSK-PAR-BUF", TransferTaskType.Outbound, 60, loc24.Code, "CONVEYOR-01", "OUT-BUF");
        await ctx.Tasks.AddAsync(parentTask);
        await ctx.Db.SaveChangesAsync();

        await relocation.ScheduleClearanceAsync(parentTask, plan.ClearanceSteps, "tester");
        await ctx.Db.SaveChangesAsync();

        var clearances = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Where(t => t.Type == TransferTaskType.Clearance)
            .OrderBy(t => t.Id)
            .ToList();
        Assert.Equal(2, clearances.Count);

        // 由外到里依次完成清障
        await callback.OnTaskCompletedAsync(clearances[0].Id);
        await callback.OnTaskCompletedAsync(clearances[1].Id);

        var outerBufId = cOuter.StagingBufferId!.Value;
        var innerBufId = cInner.StagingBufferId!.Value;
        Assert.NotEqual(outerBufId, innerBufId);

        // 模拟父任务完成后触发恢复
        parentTask.Start();
        parentTask.Complete();
        await ctx.Db.SaveChangesAsync();
        await relocation.TryTriggerRestoreAsync(parentTask);
        await ctx.Db.SaveChangesAsync();

        var restores = (await ctx.Tasks.ListChildrenAsync(parentTask.Id))
            .Where(t => t.Type == TransferTaskType.Restore)
            .OrderBy(t => t.Id)
            .ToList();
        Assert.Equal(2, restores.Count);

        // 先恢复里层（innerBufId -> loc23）：仅 cInner 回到 InStock，cOuter 仍保持 Staged 在 outerBufId
        await callback.OnTaskCompletedAsync(restores[0].Id);
        Assert.Equal(ContainerStatus.InStock, cInner.Status);
        Assert.Null(cInner.StagingBufferId);
        Assert.Equal(loc23.Id, cInner.LocationId);
        Assert.Equal(ContainerStatus.Staged, cOuter.Status);
        Assert.Equal(outerBufId, cOuter.StagingBufferId);

        // 再恢复外层（outerBufId -> loc22）：cOuter 回到 InStock
        await callback.OnTaskCompletedAsync(restores[1].Id);
        Assert.Equal(ContainerStatus.InStock, cOuter.Status);
        Assert.Null(cOuter.StagingBufferId);
        Assert.Equal(loc22.Id, cOuter.LocationId);
    }
```

- [ ] **Step 2: 运行后端测试验证 `PublishGetAndRollback_ReturnPersistedBufferIds` 编译/断言失败**

Run (with `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter "PublishGetAndRollback_ReturnPersistedBufferIds|TwoBuffersRestoreSequentially_UpdatesOnlyMatchingContainerStagingBufferId"
```
Expected: FAIL（`LayoutBufferDraft` 尚未定义 `Id` 属性）。

- [ ] **Step 3: 实现后端 `LayoutBufferDraft.Id` 与 `LayoutService` 映射**

1. 修改 `WcsDemoSolution/src/WcsDemo.Wms/Services/LayoutModels.cs`：

```csharp
/// <summary>布局缓冲位草稿（已发布视图会填充数据库主键 Id）。</summary>
public sealed record LayoutBufferDraft(
    string Code,
    int Layer,
    int Row,
    int Column,
    int Capacity,
    long? Id = null);
```

2. 修改 `WcsDemoSolution/src/WcsDemo.Wms/Services/LayoutService.cs`：
   - 在 `PublishAsync` 中（`await unitOfWork.SaveChangesAsync(innerCt);` 之后构造 `result` 时），将最后一个参数由 `validated.Buffers` 改为：
     ```csharp
     buffers.Select(b => new LayoutBufferDraft(b.Code, b.Layer, b.Row, b.Column, b.Capacity, b.Id)).ToList()
     ```
   - 在 `BuildPublishedView` 中将缓冲位映射改为：
     ```csharp
     buffers.Select(b => new LayoutBufferDraft(b.Code, b.Layer, b.Row, b.Column, b.Capacity, b.Id)).ToList()
     ```

- [ ] **Step 4: 在前端 `layouts.spec.ts` 与 `LiveMonitorView.spec.ts` 编写失败测试**

1. 在 `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/layouts.spec.ts` 追加断言：
   - `fromPublishedLayoutDto` 保留缓冲位 `id`；
   - `toLayoutDraftDto` 剥离缓冲位 `id`（不将其发往发布接口或导出 JSON）。
2. 在 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LiveMonitorView.spec.ts` 追加回归测试：

```ts
  it('同层两缓冲位按真实 buffer.id 精确绑定，缓冲位 1 先恢复后不影响缓冲位 2 的暂存徽标', async () => {
    const starter = createStarterLayout()
    const layer1Buffers = [
      { id: 101, code: 'BUF-L1-1', layer: 1, row: 3, column: 2, capacity: 1 },
      { id: 102, code: 'BUF-L1-2', layer: 1, row: 3, column: 3, capacity: 1 },
    ]
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      buffers: layer1Buffers,
      warehouseId: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-12-14T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 1, code: 'R2-C01-L1', row: 2, column: 1, layer: 1, status: 'Free' },
      { id: 2, code: 'R2-C02-L1', row: 2, column: 2, layer: 1, status: 'Free' },
    ])
    // 场景 1：两个缓冲位均暂存
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValueOnce([
      {
        id: 11, barcode: 'CNT-1', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'Staged', locationId: null, locationCode: null, row: null, column: null, layer: null,
        stagingBufferId: 101, originalLocationId: 1, stagedByTaskId: 50,
        batchNo: '20261214', inboundAt: '2026-12-14T08:00:00Z',
      },
      {
        id: 12, barcode: 'CNT-2', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'Staged', locationId: null, locationCode: null, row: null, column: null, layer: null,
        stagingBufferId: 102, originalLocationId: 2, stagedByTaskId: 50,
        batchNo: '20261214', inboundAt: '2026-12-14T08:01:00Z',
      },
    ])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    const bothStaged = (wrapper.getComponent(WarehouseCanvas).props('locationOverlays') ?? [])
      .filter((o) => (o.bufferOccupiedCount ?? 0) > 0)
    expect(bothStaged).toEqual([
      { row: 3, column: 2, status: 'Reserved', bufferOccupiedCount: 1 },
      { row: 3, column: 3, status: 'Reserved', bufferOccupiedCount: 1 },
    ])

    // 场景 2：缓冲位 1 (id=101) 恢复到库位 1，仅剩缓冲位 2 (id=102) 暂存 -> 必须仅保留 (3,3)，清空 (3,2)
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValueOnce([
      {
        id: 11, barcode: 'CNT-1', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'InStock', locationId: 1, locationCode: 'R2-C01-L1', row: 2, column: 1, layer: 1,
        stagingBufferId: null, originalLocationId: null, stagedByTaskId: null,
        batchNo: '20261214', inboundAt: '2026-12-14T08:00:00Z',
      },
      {
        id: 12, barcode: 'CNT-2', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'Staged', locationId: null, locationCode: null, row: null, column: null, layer: null,
        stagingBufferId: 102, originalLocationId: 2, stagedByTaskId: 50,
        batchNo: '20261214', inboundAt: '2026-12-14T08:01:00Z',
      },
    ])
    realtimeHandlers.get('TaskCompleted')?.forEach((fn) => fn({ taskId: 61 }))
    await flushPromises()

    const onlyBuf2Staged = (wrapper.getComponent(WarehouseCanvas).props('locationOverlays') ?? [])
      .filter((o) => (o.bufferOccupiedCount ?? 0) > 0)
    expect(onlyBuf2Staged).toEqual([
      { row: 3, column: 3, status: 'Reserved', bufferOccupiedCount: 1 },
    ])

    // 场景 3：缓冲位 2 (id=102) 也恢复后，全部暂存徽标清空
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValueOnce([
      {
        id: 11, barcode: 'CNT-1', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'InStock', locationId: 1, locationCode: 'R2-C01-L1', row: 2, column: 1, layer: 1,
        stagingBufferId: null, originalLocationId: null, stagedByTaskId: null,
        batchNo: '20261214', inboundAt: '2026-12-14T08:00:00Z',
      },
      {
        id: 12, barcode: 'CNT-2', itemId: 1, sku: 'SKU-A', itemName: '物料A', quantity: 1,
        status: 'InStock', locationId: 2, locationCode: 'R2-C02-L1', row: 2, column: 2, layer: 1,
        stagingBufferId: null, originalLocationId: null, stagedByTaskId: null,
        batchNo: '20261214', inboundAt: '2026-12-14T08:01:00Z',
      },
    ])
    realtimeHandlers.get('TaskCompleted')?.forEach((fn) => fn({ taskId: 62 }))
    await flushPromises()

    const noneStaged = (wrapper.getComponent(WarehouseCanvas).props('locationOverlays') ?? [])
      .filter((o) => (o.bufferOccupiedCount ?? 0) > 0)
    expect(noneStaged).toEqual([])

    wrapper.unmount()
  })
```

- [ ] **Step 5: 实现前端 `LayoutBufferDto.id` 与 `LiveMonitorView.vue` 精确绑定**

1. `WcsDemoSolution/src/WcsDemo.Web/src/types/layout.ts`：
   ```ts
   export interface LayoutBufferDto {
     id?: number | null
     code: string
     layer: number
     row: number
     column: number
     capacity: number
   }
   ```
2. `WcsDemoSolution/src/WcsDemo.Web/src/api/layouts.ts`：`toLayoutDraftDto` 显式剥离 `id`：
   ```ts
   buffers: draft.buffers.map((b) => ({
     code: b.code,
     layer: b.layer,
     row: b.row,
     column: b.column,
     capacity: b.capacity,
   })),
   ```
3. `WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue`：重写 `locationOverlays` 中的缓冲位统计逻辑：
   ```ts
   const bufferById = new Map<number, PublishedLayoutModel['buffers'][number]>()
   for (const b of layout.value?.buffers ?? []) {
     if (b.id != null) bufferById.set(b.id, b)
   }
   const exactBufferCounts = new Map<number, number>()
   const fallbackStagedByBufferCount = new Map<number, number>()

   for (const c of containers.value) {
     if (c.locationId != null) containerByLocId.set(c.locationId, c)
     if (c.status === 'Staged' && c.stagingBufferId != null) {
       const matchedBuffer = bufferById.get(c.stagingBufferId)
       if (matchedBuffer) {
         if (matchedBuffer.layer === currentLayer.value) {
           exactBufferCounts.set(
             c.stagingBufferId,
             (exactBufferCounts.get(c.stagingBufferId) ?? 0) + 1,
           )
         }
       } else if (
         bufferById.size === 0 &&
         c.originalLocationId != null &&
         locationLayerById.get(c.originalLocationId) === currentLayer.value
       ) {
         fallbackStagedByBufferCount.set(
           c.stagingBufferId,
           (fallbackStagedByBufferCount.get(c.stagingBufferId) ?? 0) + 1,
         )
       }
     }
   }
   ```
   随后优先遍历 `exactBufferCounts` 按 `matchedBuffer.row/column` 直接输出精确叠加层；仅当 `fallbackStagedByBufferCount.size > 0` 时保留原有兜底逻辑以兼容无 `id` 的历史单测夹具。

- [ ] **Step 6: 运行后端与前端单测验证通过**

Run:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter "PublishGetAndRollback_ReturnPersistedBufferIds|TwoBuffersRestoreSequentially_UpdatesOnlyMatchingContainerStagingBufferId"
```
```powershell
Set-Location WcsDemoSolution/src/WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npx vitest run src/api/__tests__/layouts.spec.ts src/views/__tests__/LiveMonitorView.spec.ts }
```
Expected: 全部 PASS。

- [ ] **Step 7: Commit**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wms/Services/LayoutModels.cs WcsDemoSolution/src/WcsDemo.Wms/Services/LayoutService.cs WcsDemoSolution/src/WcsDemo.Web/src/types/layout.ts WcsDemoSolution/src/WcsDemo.Web/src/api/layouts.ts WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue WcsDemoSolution/tests/WcsDemo.Wms.Tests/LayoutAndSettingsServiceTests.cs WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/layouts.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LiveMonitorView.spec.ts
git commit -m "fix: expose buffer position IDs and bind monitor staging badges by exact buffer ID"
```

---

### Task 2: 清障由外到里、恢复由里到外严格串行派单与待恢复空库位免误拦（修复问题 1）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/RelocationService.cs:150-291`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:2230-2270,3080-3123`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`

**Interfaces:**
- Consumes: `ITransferTaskRepository.ListChildrenAsync(long parentTaskId, CancellationToken)`、`ITransferTaskRepository.ListAllAsync(TransferTaskStatus?, TransferTaskType?, int, CancellationToken)`
- Produces:
  - `RelocationService` 保证同一 `ParentTaskId` 下 `Clearance` 任务 `Id` 严格由外到里递增、`Restore` 任务 `Id` 严格由里到外递增
  - `WcsEngine.DispatchQueuedTasksAsync` 串行前置门禁：同父任务同类型（`Clearance` / `Restore`）的前序子任务（`sibling.Id < task.Id`）全部 `Completed` 后才允许派发下一子任务
  - `WcsEngine.LoadBlockedCargoCellsAsync` 豁免未启动的 `Queued` 恢复任务目标空库位

- [ ] **Step 1: 在 `WcsEngineTests.cs` 编写失败测试（验证清障串行与恢复串行）**

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` 新增 3 个单测：
1. `ClearanceTasks_SameParent_DispatchedStrictlyOuterToInnerOneByOne`：
   - 构造两台同层空闲穿梭车（`SHUTTLE-01`、`SHUTTLE-02`）与同一父任务下的 2 个 `Clearance` 子任务（`C1` 外层 `R2-C02-L01 -> BUF-1`，`C2` 里层 `R2-C03-L01 -> BUF-2`，`C1.Id < C2.Id`）。
   - 启动引擎并推进至首次下发：断言**仅 `C1` 进入 `Executing` 且仅有 1 台穿梭车出发**，`C2` 保持 `Queued` 且另一台穿梭车保持 `Idle` 未收到任何 `MoveTo`。
   - 模拟 `C1` 完成全部步骤（`Fetch` -> `MoveTo` -> `Store`）且 `WmsTaskCompletionCallback` 落账完成：断言 `C1.Status == Completed` 后，`C2` 立即进入 `Executing` 并正常派车出发！
2. `ClearanceTasks_PredecessorFailed_BlocksInnerClearanceUntilRequeuedAndCompleted`：
   - 当 `C1` 处于 `Failed` 状态时，即使有两台空闲车，`C2` 仍必须保持 `Queued` 不派单；人工 `Requeue` 并完成 `C1` 后，`C2` 才开始派单。
3. `RestoreTasks_SameParent_DispatchedStrictlyInnerToOuter_AndInnerCanPassQueuedOuterLockedLocation`：
   - 构造深巷道（入口 `R2-C01` -> 外层 `R2-C02`（`Locked`，`R2` 目标）-> 里层 `R2-C03`（`Locked`，`R1` 目标）），两台空闲穿梭车，同父任务下 2 个 `Restore` 子任务（`R1: BUF-2 -> R2-C03`，`R2: BUF-1 -> R2-C02`，`R1.Id < R2.Id`）。
   - 启动引擎：断言**仅 `R1` 启动**（`R2` 保持 `Queued`），且 `R1` 载货能顺利穿过外层处于 `Locked` 状态的空库位 `R2-C02` 到达 `R2-C03` 并完成；待 `R1` 完成后，`R2` 才启动并放货至 `R2-C02` 完成。

- [ ] **Step 2: 运行测试验证当前实现失败（多车并发出发且里层恢复被外层 Locked 阻挡）**

Run (with `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "ClearanceTasks_SameParent_DispatchedStrictlyOuterToInnerOneByOne|ClearanceTasks_PredecessorFailed_BlocksInnerClearanceUntilRequeuedAndCompleted|RestoreTasks_SameParent_DispatchedStrictlyInnerToOuter_AndInnerCanPassQueuedOuterLockedLocation"
```
Expected: FAIL（两台车同时出发，且深巷道里层恢复受阻）。

- [ ] **Step 3: 实现 `RelocationService` 严格有序落库与 `WcsEngine` 串行门禁及待恢复空位豁免**

1. 修改 `WcsDemoSolution/src/WcsDemo.Wms/Services/RelocationService.cs`：
   - 在 `ScheduleClearanceAsync` 的 `foreach (var step in clearanceSteps)` 循环末尾调用 `await unitOfWork.SaveChangesAsync(ct);`，保证在任何关系型/内存提供程序下，各清障子任务的自增 `Id` 严格按 `clearanceSteps`（由外到里）递增。
   - 在 `TryTriggerRestoreAsync` 的 `foreach (var container in stagedContainers)` 循环内新增 `failedTask` 或 `restoreTask` 后调用 `await unitOfWork.SaveChangesAsync(ct);`，保证各恢复子任务的自增 `Id` 严格按 LIFO（由里到外）递增。

2. 修改 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`：
   - 在 `DispatchQueuedTasksAsync` 中维护每 tick 缓存 `var siblingsByParent = new Dictionary<long, IReadOnlyList<TransferTask>>();`，在遍历 `queued` 的开头新增门禁：
     ```csharp
     if (task.ParentTaskId.HasValue
         && task.Type is TransferTaskType.Clearance or TransferTaskType.Restore)
     {
         if (!siblingsByParent.TryGetValue(task.ParentTaskId.Value, out var siblings))
         {
             siblings = await taskRepo.ListChildrenAsync(task.ParentTaskId.Value, ct);
             siblingsByParent[task.ParentTaskId.Value] = siblings;
         }

         var hasIncompletePredecessor = siblings.Any(s =>
             s.Type == task.Type
             && s.Id < task.Id
             && (s.Status != TransferTaskStatus.Completed || _activeTasks.ContainsKey(s.Id)));
         if (hasIncompletePredecessor)
             continue;
     }
     ```
   - 在 `LoadBlockedCargoCellsAsync(IServiceProvider sp, CancellationToken ct)` 中豁免未执行 `Queued` 恢复任务的目标空库位：
     ```csharp
     var pendingRestoreTargets = new HashSet<GridCoord>();
     if (_topology is not null)
     {
         var taskRepo = sp.GetRequiredService<ITransferTaskRepository>();
         var queuedRestores = await taskRepo.ListAllAsync(
             TransferTaskStatus.Queued, TransferTaskType.Restore, 200, ct);
         foreach (var qr in queuedRestores)
         {
             if (!_activeTasks.ContainsKey(qr.Id)
                 && _topology.TryResolveCode(qr.TargetCode, out var restoreTargetCoord))
             {
                 pendingRestoreTargets.Add(restoreTargetCoord);
             }
         }
     }

     foreach (var status in new[] { LocationStatus.Occupied, LocationStatus.Reserved, LocationStatus.Locked })
     {
         foreach (var loc in await locationRepo.ListByStatusAsync(status, ct))
         {
             var coord = new GridCoord(loc.Layer, loc.Row, loc.Column);
             if (status == LocationStatus.Locked && pendingRestoreTargets.Contains(coord))
                 continue;
             blocked.Add(coord);
         }
     }
     ```

- [ ] **Step 4: 运行测试验证全部通过**

Run (with `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "ClearanceTasks_SameParent_DispatchedStrictlyOuterToInnerOneByOne|ClearanceTasks_PredecessorFailed_BlocksInnerClearanceUntilRequeuedAndCompleted|RestoreTasks_SameParent_DispatchedStrictlyInnerToOuter_AndInnerCanPassQueuedOuterLockedLocation"
```
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj
```
Expected: 全部 PASS。

- [ ] **Step 5: Commit**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wms/Services/RelocationService.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs
git commit -m "feat(wcs): serialize clearance outer-to-inner and restore inner-to-outer per parent task"
```

---

### Task 3: 扩展 `TransferTaskType`（`LeaveConveyor` / `Yield`）及编排、回调与前端标签适配（零数据库迁移）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskType.cs:1-14`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/WmsTaskCompletionCallback.cs:25-33`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs:90-107,255-276,410-427`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:2335-2342,2464-2470,2506-2517`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts:7-16`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/utils/formatters.ts:282-292`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TransferTaskOrchestratorTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/formatters.spec.ts`

**Interfaces:**
- Consumes: `TransferTask.OrderNo`（设备定向辅助任务约定存放目标穿梭车 `DeviceId`）
- Produces:
  - `TransferTaskType.LeaveConveyor`、`TransferTaskType.Yield`
  - `TransferTaskOrchestrator.SelectShuttleCandidateForTask`、`BuildStagesForNewTask`、`BuildStagesForRecovery` 对两类新任务的完整支持
  - 前端 `TransferTaskType` 与 `TASK_TYPE_META` 映射（`'驶离输送线'` / `'空闲让道'`）

- [ ] **Step 1: 在 `TransferTaskOrchestratorTests.cs`、`RelocationAndCallbackTests.cs` 与 `formatters.spec.ts` 编写失败测试**

1. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TransferTaskOrchestratorTests.cs` 追加 3 个单测：
   - `SelectShuttleCandidateForTask_LeaveConveyorAndYield_SelectsOnlyTargetIdleUnloadedShuttle`：验证 `LeaveConveyor` 与 `Yield` 仅选中 `OrderNo` 指定的在线、已上报、空闲非充电、空载、非轿厢内穿梭车；若该车载货或充电中或繁忙返回 `null`。
   - `BuildStagesForNewTask_LeaveConveyor_BuildsSameLayerEmptyMoveStage`：验证 `LeaveConveyor` 生成空载 `ShuttleMoveStage(shuttleId, targetCoord, IsLoaded: false)`。
   - `BuildStagesForNewTask_Yield_RejectsCrossLayerTargetAndBuildsSameLayerMoveStage`：验证 `Yield` 同层目标生成 `ShuttleMoveStage(shuttleId, targetCoord, IsLoaded: false)`，而跨层目标返回 `null`（严禁让道任务乘提升机）。
2. 在 `WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs` 追加测试 `OnTaskCompletedAsync_LeaveConveyorAndYield_NoOpsWithoutMutatingInventory`：验证两类辅助任务完成回调直接返回、不抛异常、不修改任何库位/库存。
3. 在 `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/formatters.spec.ts` 追加断言：
   ```ts
   expect(getTaskTypeLabel('LeaveConveyor')).toBe('驶离输送线')
   expect(getTaskTypeLabel('Yield')).toBe('空闲让道')
   ```

- [ ] **Step 2: 运行测试验证编译/类型失败**

Run (with `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "LeaveConveyor|Yield"
```
Expected: FAIL（`TransferTaskType.LeaveConveyor` 与 `TransferTaskType.Yield` 尚未定义）。

- [ ] **Step 3: 实现领域枚举、WMS 回调、WCS 编排与前端映射**

1. `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskType.cs`：
   ```csharp
   public enum TransferTaskType
   {
       Inbound,
       Outbound,
       Move,
       Clearance,
       Restore,
       Charge,
       LeaveCharger,
       IdleCharge,
       LeaveConveyor,
       Yield,
   }
   ```
2. `WcsDemoSolution/src/WcsDemo.Wms/Services/WmsTaskCompletionCallback.cs` 第 30 行：
   ```csharp
   if (task.Type is TransferTaskType.Charge
       or TransferTaskType.IdleCharge
       or TransferTaskType.LeaveCharger
       or TransferTaskType.LeaveConveyor
       or TransferTaskType.Yield)
       return;
   ```
3. `WcsDemoSolution/src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs`：
   - `SelectShuttleCandidateForTask`（第 92 行）：
     ```csharp
     if (task.Type is TransferTaskType.Charge
         or TransferTaskType.LeaveCharger
         or TransferTaskType.IdleCharge
         or TransferTaskType.LeaveConveyor
         or TransferTaskType.Yield)
     {
         if (string.IsNullOrWhiteSpace(task.OrderNo))
             return null;
         var owner = _stateStore.TryGet(task.OrderNo);
         if (owner is null || !owner.IsConnected || !owner.HasReported || owner.Position is null)
             return null;
         var rejectCharging = task.Type is TransferTaskType.IdleCharge
             or TransferTaskType.LeaveConveyor
             or TransferTaskType.Yield;
         if (busyShuttleIds.Contains(owner.DeviceId)
             || owner.State is DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline
             || (rejectCharging && owner.State == DeviceRunState.Charging)
             || owner.IsLoaded || owner.InHoist)
             return null;
         return new ShuttleSelectionResult(owner.DeviceId, ShuttleSelectionTier.Idle);
     }
     ```
   - `BuildStagesForNewTask`（第 265 行附近）：
     ```csharp
     case TransferTaskType.LeaveCharger:
     case TransferTaskType.LeaveConveyor:
     {
         if (!topology.TryResolveCode(task.TargetCode, out var standbyCoord))
             return null;
         return BuildShuttleReachStages(
             topology, shuttleId, shuttleCoord, standbyCoord, isLoaded: false, blockedCargoCells);
     }

     case TransferTaskType.Yield:
     {
         if (!topology.TryResolveCode(task.TargetCode, out var yieldCoord))
             return null;
         // 让道任务严禁跨层或乘提升机
         if (yieldCoord.Layer != shuttleCoord.Layer || topology.IsHoistAccess(yieldCoord))
             return null;
         return BuildShuttleReachStages(
             topology, shuttleId, shuttleCoord, yieldCoord, isLoaded: false, blockedCargoCells);
     }
     ```
   - `BuildStagesForRecovery`（第 411 行附近）：将 `TransferTaskType.LeaveConveyor` 与 `TransferTaskType.Yield` 纳入同段空载移动恢复（其中 `Yield` 若 `targetCoord.Layer != currentCoord.Layer || topology.IsHoistAccess(targetCoord)` 返回 `null`）。
4. `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`：
   - 新增辅助判定 `private static bool IsDeviceAuxiliaryTask(TransferTaskType type) => type is TransferTaskType.Charge or TransferTaskType.IdleCharge or TransferTaskType.LeaveCharger or TransferTaskType.LeaveConveyor or TransferTaskType.Yield;`
   - 在 `DispatchQueuedTasksAsync`（第 2336 行低电量告警过滤）与 `EvaluateBatteryPoliciesAsync`（第 2507 行 `hasQueuedBusinessTasks` 及第 2510 行 `activeBatteryTaskShuttles` 占位集合）中统一使用 `IsDeviceAuxiliaryTask(t.Type)`，确保正在执行或排队 `LeaveConveyor`/`Yield` 的穿梭车不会被重复下发自动充电任务。
5. `WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts` 与 `WcsDemoSolution/src/WcsDemo.Web/src/utils/formatters.ts`：
   - `TransferTaskType` 追加 `| 'LeaveConveyor' | 'Yield'`；
   - `TASK_TYPE_META` 追加：
     ```ts
     LeaveConveyor: { label: '驶离输送线', type: 'info' },
     Yield: { label: '空闲让道', type: 'warning' },
     ```

- [ ] **Step 4: 验证构建、测试与零 EF Core 模型差异**

Run (with `BypassSandbox: true`):
```powershell
dotnet build WcsDemoSolution/WcsDemoSolution.sln -p:UseSharedCompilation=false -m:1; if ($LASTEXITCODE -eq 0) { dotnet ef migrations has-pending-model-changes --no-build --project WcsDemoSolution/src/WcsDemo.Infrastructure --startup-project WcsDemoSolution/src/WcsDemoWebApi }
```
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "LeaveConveyor|Yield"
```
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter "OnTaskCompletedAsync_LeaveConveyorAndYield"
```
```powershell
Set-Location WcsDemoSolution/src/WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npx vitest run src/utils/__tests__/formatters.spec.ts }
```
Expected: 全部 PASS，EF Core 零待生成迁移。

- [ ] **Step 5: Commit**

```powershell
git add WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskType.cs WcsDemoSolution/src/WcsDemo.Wms/Services/WmsTaskCompletionCallback.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts WcsDemoSolution/src/WcsDemo.Web/src/utils/formatters.ts WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TransferTaskOrchestratorTests.cs WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/formatters.spec.ts
git commit -m "feat: add LeaveConveyor and Yield task types with orchestrator, callback, and UI support"
```

---

### Task 4: 统一安全离输送线与空闲车让道连通性评估器（`StandbyAndYieldEvaluator`）

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/StandbyAndYieldEvaluator.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/StandbyAndYieldEvaluatorTests.cs`

**Interfaces:**
- Consumes: `WcsGridTopology`（`FindStandbyCells`、`GetCellsOnLayer`、`GetConveyors`、`GetChargingStations`、`GetHoistIds`、`GetHoistWaitingCells`、`IsHoistAccess`、`IsChargingStation`、`TryGetConveyorAt`、`TryGetCell`）、`RoutePlanner.FindPath`
- Produces:
  ```csharp
  public static class StandbyAndYieldEvaluator
  {
      public static GridCoord? SelectSafeConveyorStandbyCoord(
          WcsGridTopology topology,
          RoutePlanner routePlanner,
          GridCoord conveyorCoord,
          IReadOnlySet<GridCoord> occupiedCellsByOthers,
          IReadOnlySet<GridCoord> physicalCellsByOthers,
          IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
          IReadOnlySet<GridCoord> occupiedConveyorsByOthers,
          IReadOnlySet<GridCoord> claimedStandbyThisTick,
          IReadOnlySet<GridCoord> otherShuttlesOnSameLayer,
          IReadOnlySet<GridCoord> blockedCargoCells);

      public static GridCoord? SelectSafeYieldCoord(
          WcsGridTopology topology,
          RoutePlanner routePlanner,
          GridCoord blockerCoord,
          GridCoord blockedShuttleCoord,
          GridCoord blockedTaskTarget,
          bool blockedTaskIsLoaded,
          IReadOnlySet<GridCoord> blockedTaskPathCells,
          IReadOnlySet<GridCoord> occupiedCellsByOthersOfBlocker,
          IReadOnlySet<GridCoord> physicalCellsByOthersOfBlocker,
          IReadOnlySet<GridCoord> physicalCellsByOthersOfBlockedShuttle,
          IReadOnlySet<GridCoord> occupiedChargingStationsByOthers,
          IReadOnlySet<GridCoord> occupiedConveyors,
          IReadOnlySet<GridCoord> otherShuttlesOnSameLayer,
          IReadOnlySet<GridCoord> blockedCargoCells);
  }
  ```

- [ ] **Step 1: 创建 `StandbyAndYieldEvaluatorTests.cs` 编写全场景失败测试**

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/StandbyAndYieldEvaluatorTests.cs` 编写以下 7 个单元测试：
1. `SelectSafeConveyorStandbyCoord_BottleneckConveyorDoor_SkipsCutVerticesAndPicksSafeStandbyCell`：
   - 输送线位于单入口支路末端，门口 `Buffer` 与支路拐角 `Aisle` 均为割点；验证跳过门口割点并选中不阻断输送线的安全待命格。
2. `SelectSafeConveyorStandbyCoord_ProtectsBothConveyorAndChargingStation_SkipsChargerDoor`：
   - 本层同时存在输送线与瓶颈充电桩；离输送线最近的待命格恰好封死充电桩唯一入口；验证跳过该格并选择同时保证输送线与充电桩可达的待命格。
3. `SelectSafeConveyorStandbyCoord_PrefersEmptyBufferOrAisleOverCargoOccupiedBuffer`：
   - 同层有两个安全缓冲位，其中近处缓冲位含暂存货物（在 `blockedCargoCells` 中）、远处缓冲位或过道为空；验证优先选中不含货物的安全待命格。
4. `SelectSafeConveyorStandbyCoord_AllCandidatesWouldIsolateConveyor_ReturnsNull`：
   - 仅有一条单出口死胡同且唯一待命格会彻底封死输送线对外连通；验证返回 `null`。
5. `SelectSafeYieldCoord_CorridorBlockedByIdleShuttle_MovesOffPathAndUnblocksBlockedTask`：
   - 窄走廊 `(1,2,1)->(1,2,2)->(1,2,3)->(1,2,4)` 被位于 `(1,2,2)` 的空闲车挡住，旁边有侧向过道/空库位 `(1,3,2)` 及路径上前方格 `(1,2,3)`；验证绝不选路径上的 `(1,2,3)`，精准选中 `(1,3,2)`，且移走后被堵车可畅通到达 `(1,2,4)`。
6. `SelectSafeYieldCoord_NeverEntersHoistAccessOrHoistWaitingCellOrBlocksHoistCorridor`：
   - 挡路车周围邻居包含：`HoistAccess`、提升机外侧等候格 `GetHoistWaitingCells`、以及提升机通往主过道的唯一瓶颈格，另有一处安全空库位/侧向过道；验证前三类全部被严格排除，仅选中安全格；若移除安全格，验证返回 `null`（绝不为了凑数而堵提升机或充电桩或输送线）。
7. `SelectSafeYieldCoord_NeverBlocksNearbyConveyorOrChargingStation`：
   - 挡路车周围仅剩会封死输送线或充电桩的格与一处稍远的安全格；验证跳过封堵输送线/充电桩的近格，选中稍远的安全格。

- [ ] **Step 2: 运行测试验证编译失败**

Run (with `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "StandbyAndYieldEvaluatorTests"
```
Expected: FAIL（`StandbyAndYieldEvaluator` 尚未创建）。

- [ ] **Step 3: 创建 `StandbyAndYieldEvaluator.cs` 实现两类安全评估算法**

在 `WcsDemoSolution/src/WcsDemo.Wcs/Routing/StandbyAndYieldEvaluator.cs` 实现完整评估器（无外部依赖，纯静态无状态）：
1. **共享同层拓扑上下文 `LayerProtectionContext`**：
   - 一次性提取本层 `LocationCoords`、`ConveyorCoords`、`ChargingStationCoords`、`HoistWaitingGroups`、`AllHoistWaitingCells`、`SoleHoistWaitingCells`。
2. **共享锚点可达性 BFS `EvaluateAnchorReachability(topology, anchorCoord, blocked, context)`**：
   - 从 `anchorCoord` 做不进入 `HoistAccess` 的 BFS，统计：
     - `ReachableHoistCount`（能到达至少一个外侧等候格的提升机台数）
     - `ReachableOtherShuttleCount`（本层他车可达数）
     - `ReachableConveyorCount`（本层其他输送线可达数）
     - `ReachableStationCount`（本层充电桩可达数）
     - `ReachableLocationCount`（本层库位可达数）
     - `ReachableFreeCellCount`（自由可达格总数）
   - 封装统一设施硬底线校验 `EvaluateFacilityProtection(anchor, before, after, isPrimaryDepartingAnchor)`：
     - 硬底线 1：原本有任意外部锚点（提升机/他车/输送线/充电桩/库位），停靠后不得归零；
     - 硬底线 2：原本 `ReachableFreeCellCount >= 3`，停靠后不得 `<= 1`；
     - 硬底线 3：对当前离场输送线/充电桩，原本有提升机或他车或库位可达时，不得全部截断；
     - 返回 `(Passed, PreservesAllPrimary, PreservesAllLocations, PreservedAnchors, PreservedLocations, PreservedFreeCells)`。
3. **`SelectSafeConveyorStandbyCoord` 细节**：
   - 候选来源：`topology.FindStandbyCells(layer, conveyorCoord)`（天然仅含 `Buffer` 与 `Aisle`，排除 `Conveyor`、`ChargingStation`、`HoistAccess`、`Location`）。
   - 跳过条件：`candidate == conveyorCoord`、位于 `occupiedCellsByOthers` / `claimedStandbyThisTick` / `occupiedConveyorsByOthers`。
   - 自身可达：`routePlanner.FindPath(topology, conveyorCoord, candidate, isLoaded: false, EmptyCoords, occupiedChargingStationsByOthers, reachDynamicAvoid, preferConflictFree: true, allowFallbackOnDynamicBlock: false, avoidGoalIfDynamicBlocked: true, allowHoistAccess: false)`，其中 `reachDynamicAvoid = physicalCellsByOthers ∪ claimedStandbyThisTick ∪ (occupiedConveyorsByOthers \ {conveyorCoord})`。
   - 保护锚点集合：本层**全部输送线**（含 `conveyorCoord`）+ 本层**全部充电桩**；停靠 `candidate` 后必须全部通过硬底线；若 `soleHoistWaitingCells.Contains(candidate)` 降级 `Tier`（绝不优先占提升机唯一入口）。
   - 排序优先级：`Tier (0/1/2)` > （`Tier > 0` 时保留锚点/库位/自由格更多）> `CargoPenalty`（不在 `blockedCargoCells` 为 0，在为 1）> `KindRank`（`Buffer=0, Aisle=1`）> `Distance` > `Row` > `Column`。
4. **`SelectSafeYieldCoord` 细节**：
   - 候选来源：`topology.GetCellsOnLayer(layer)` 全部格，硬过滤：
     - 排除 `candidate == blockerCoord`
     - 排除 `blockedTaskPathCells.Contains(candidate)`（必须彻底让出被堵车路径，含起终点）
     - 排除 `GridCellKind.HoistAccess`、`GridCellKind.Conveyor`、`GridCellKind.ChargingStation`
     - 排除 `context.AllHoistWaitingCells.Contains(candidate)`（绝不停在任何提升机外侧进出格上！）
     - 排除 `occupiedCellsByOthersOfBlocker.Contains(candidate)`、`occupiedChargingStationsByOthers.Contains(candidate)`、`occupiedConveyors.Contains(candidate)`
   - 自身可达：`routePlanner.FindPath(topology, blockerCoord, candidate, isLoaded: false, EmptyCoords, occupiedChargingStationsByOthers, reachDynamicAvoid, preferConflictFree: true, allowFallbackOnDynamicBlock: false, avoidGoalIfDynamicBlocked: true, allowHoistAccess: false)`，其中 `reachDynamicAvoid = physicalCellsByOthersOfBlocker ∪ occupiedConveyors ∪ { blockedShuttleCoord }`。
   - 保护集合（基线按移走 `blockerCoord` 后的真实畅通态计算，再叠加 `candidate` 评估退化）：
     - 本层**全部输送线**：必须全部通过硬底线；
     - 本层**全部充电桩**：必须全部通过硬底线；
     - 本层**全部提升机**：对每台在 `layer` 有外侧等候格的提升机，分别以该提升机的外侧等候格群评估（多起点 BFS），若基线可连通外部锚点（库位/输送线/充电桩/他车）则停靠 `candidate` 后不得孤立，若基线自由格 `>= 3` 则停靠后不得 `<= 1`！
   - 评估是否打通被堵车完整路径 `unblocksFullPath`：
     - 构造 `physicalAfterYield = (physicalCellsByOthersOfBlockedShuttle \ { blockerCoord }) ∪ { candidate } ∪ (occupiedConveyors \ { blockedTaskTarget })`；
     - 若 `routePlanner.FindPath(topology, blockedShuttleCoord, blockedTaskTarget, blockedTaskIsLoaded, blockedCargoCells, occupiedChargingStationsByOthers, physicalAfterYield, preferConflictFree: true, allowFallbackOnDynamicBlock: false, avoidGoalIfDynamicBlocked: true, allowHoistAccess: false)` 非空，则 `unblocksFullPath = true`。
   - 排序优先级：`unblocksFullPath`（true=0 优先于 false=1）> `Tier (0/1/2)` > （`Tier > 0` 时保留锚点/库位/自由格更多）> `CellKindRank`（空 `Buffer`=0 < `Aisle`=1 < 空 `Location`=2 < `blockedCargo` 中 `Location/Buffer`=3）> `Distance` > `Row` > `Column`。

- [ ] **Step 4: 运行单元测试验证全部通过**

Run (with `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "StandbyAndYieldEvaluatorTests|ChargingStandbyEvaluatorTests"
```
Expected: 全部 PASS。

- [ ] **Step 5: Commit**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Routing/StandbyAndYieldEvaluator.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/StandbyAndYieldEvaluatorTests.cs
git commit -m "feat(wcs): add StandbyAndYieldEvaluator protecting conveyors, chargers, and hoists"
```

---

### Task 5: 出库完成/待搬离后自动驶离输送线（问题 3 引擎接入）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:66-76,348-402,431-515,2460-2485,2560-2632,2722-2765,2842-2860,2959-3025,3154-3220,3338-3385`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`

**Interfaces:**
- Consumes: `StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord`、`TransferTaskType.LeaveConveyor`
- Produces:
  - `WcsEngine.EvaluateConveyorLeaveAsync(CancellationToken)`：为刚完成出库（含自动确认完成与手动确认 `WaitingPickup`）且仍空闲停留在输送线格上的无载货穿梭车自动生成 `LeaveConveyor` 任务（优先级 `65`，编号前缀 `LCV-`，`OrderNo = shuttleId`）
  - 抑制机制 `_suppressedAutoLeaveConveyorShuttles` 防止失败后无限重刷

- [ ] **Step 1: 在 `WcsEngineTests.cs` 与 `WcsSimulatorEndToEndTests.cs` 编写失败测试**

1. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` 新增 4 个单测：
   - `OutboundAutoConfirm_CompletedOnConveyor_GeneratesLeaveConveyorTaskAndMovesToSafeStandby`：
     - 构造含瓶颈输送线门口（割点）与安全待命格的布局，执行出库任务（`AutoConfirmOutboundPickup = true`）。
     - 断言出库完成后，WCS 自动创建 `TransferTaskType.LeaveConveyor` 任务并驱动穿梭车驶离输送线格，停靠在**不阻断输送线与充电桩可达**的安全待命格（而非停留在输送线格或堵住输送线门口）。
   - `OutboundManualConfirm_WaitingPickup_StillLeavesConveyorToSafeStandby`：
     - `AutoConfirmOutboundPickup = false`；出库送达进入 `WaitingPickup` 保持 `ConveyorPort` 锁，同时穿梭车自动生成并完成 `LeaveConveyor` 驶离输送线格，绝不因 `ConveyorPort` 锁被卡死在输送线上。
   - `OutboundCompleted_WithQueuedRestoreOrLowBattery_PrefersBusinessOrChargeOverLeaveConveyor`：
     - 情况 A：出库完成后触发了同层 `Restore` 排队任务 -> 穿梭车直接接单 `Restore`，不生成多余的 `LeaveConveyor`。
     - 情况 B：出库完成瞬间穿梭车电量低于 `LowBatteryThreshold` -> 优先生成 `Charge` 直接驶向充电桩，不生成多余的 `LeaveConveyor`。
   - `OutboundCompleted_NoSafeStandbyAvailable_DoesNotFailOutboundAndRetriesWhenFreed`：
     - 当本层唯一安全待命格被他车占用时，出库单依然正常完成（不失败），日志去重记录不可用；待他车移走释放安全待命格后，下一拍自动生成 `LeaveConveyor` 驶离输送线。
2. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`：
   - 更新既有 `RealTcp_ChargingShuttleExceedsInterruptibleThreshold_StopsChargingAndServesOutbound_ThenStandbyDrainsAndReports`：在等待 `order.Status == OutboundOrderStatus.Completed` 时同步等待 `SHUTTLE-01` 完成离输送线回到 `Idle` 且 `Position != CONVEYOR-01` 坐标，消除自动 `LeaveConveyor` 带来的竞态并顺带验证离输送线行为；
   - 新增真实 TCP 端到端测试 `RealTcp_OutboundCompleted_ShuttleLeavesConveyorAndKeepsConveyorReachable`：验证真实模拟器下出库完成后 `SHUTTLE-01` 自动执行 `LeaveConveyor` 驶离 `CONVEYOR-01`，且紧接着发起第二笔入库任务无需人工干预直接完成。

- [ ] **Step 2: 运行新增单测验证失败**

Run (with `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "OutboundAutoConfirm_CompletedOnConveyor_GeneratesLeaveConveyorTaskAndMovesToSafeStandby|OutboundManualConfirm_WaitingPickup_StillLeavesConveyorToSafeStandby|OutboundCompleted_WithQueuedRestoreOrLowBattery_PrefersBusinessOrChargeOverLeaveConveyor|OutboundCompleted_NoSafeStandbyAvailable_DoesNotFailOutboundAndRetriesWhenFreed"
```
Expected: FAIL（出库完成后穿梭车停在输送线上，未生成 `LeaveConveyor` 任务）。

- [ ] **Step 3: 在 `WcsEngine.cs` 实现出库离输送线跟踪与安全调度**

修改 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`：
1. 新增常量与状态字段：
   ```csharp
   private const int LeaveConveyorTaskPriority = 65;

   private readonly HashSet<string> _pendingLeaveConveyorShuttles = new(StringComparer.OrdinalIgnoreCase);
   private readonly HashSet<string> _notifiedConveyorStandbyUnavailable = new(StringComparer.OrdinalIgnoreCase);
   private readonly HashSet<string> _suppressedAutoLeaveConveyorShuttles = new(StringComparer.OrdinalIgnoreCase);
   ```
   在 `TryLoadOrReloadTopologyAsync`、`HandleDeviceDisconnectedAsync` 与 `ProcessResetDeviceRequestsAsync` 中同步清理对应集合。
2. 登记待离场穿梭车：
   - 新增私有方法：
     ```csharp
     private void MarkShuttlePendingLeaveConveyorIfAtConveyor(string shuttleId)
     {
         var topology = _topology;
         if (topology is null || string.IsNullOrWhiteSpace(shuttleId))
             return;

         var st = _stateStore.TryGet(shuttleId);
         if (st is { IsConnected: true, HasReported: true, InHoist: false, Position: GridCoord pos }
             && topology.TryGetConveyorAt(pos) is not null)
         {
             _pendingLeaveConveyorShuttles.Add(st.DeviceId);
         }
     }
     ```
   - 在 `CompleteActiveTaskAsync`（当 `ctx.TaskType == TransferTaskType.Outbound` 时）与 `TransitionTaskToWaitingPickupAsync`（`TaskType == Outbound`）末尾调用 `MarkShuttlePendingLeaveConveyorIfAtConveyor(ctx.AssignedShuttleId)`（注意：在 `TransitionTaskToWaitingPickupAsync` 中须置于 `await DispatchQueuedTasksAsync(now, ct)` **之前**，这样若 `DispatchQueuedTasksAsync` 立刻把车派去执行下一任务会自动清掉待离场标记！）。
3. 清理待离场标记：
   - 在 `HandleStatusReportedAsync`：若穿梭车状态为 `Fault`/`Offline`/`Busy`/`Charging`、或 `InHoist`、或 `IsLoaded`、或 `Position` 不再位于输送线格，执行 `_pendingLeaveConveyorShuttles.Remove(runtime.DeviceId)`、`_notifiedConveyorStandbyUnavailable.Remove(runtime.DeviceId)`、`_suppressedAutoLeaveConveyorShuttles.Remove(runtime.DeviceId)`。
   - 在 `DispatchQueuedTasksAsync` 成功启动任务（`task.Start()`）时：`_pendingLeaveConveyorShuttles.Remove(shuttleId)`，且非 `LeaveConveyor` 或人工派发 `LeaveConveyor` 时清除 `_suppressedAutoLeaveConveyorShuttles.Remove(shuttleId)`。
   - 在 `EvaluateBatteryPoliciesAsync` 生成 `CreateChargeTaskAction` / `CreateIdleChargeTaskAction` 时：`_pendingLeaveConveyorShuttles.Remove(action.DeviceId)`。
   - 在 `SuppressAutoBatteryTask`（改名为或旁增 `SuppressAutoAuxiliaryTask`）：若 `taskType == TransferTaskType.LeaveConveyor`，将其加入 `_suppressedAutoLeaveConveyorShuttles` 防止失败后无限重刷。
4. 在 `TickAsync` 中于 `await EvaluateBatteryPoliciesAsync(ct);` 之后调用 `await EvaluateConveyorLeaveAsync(ct);`：
   ```csharp
   private async Task EvaluateConveyorLeaveAsync(CancellationToken ct)
   {
       var topology = _topology;
       if (topology is null || _recoveryPending || _pendingLeaveConveyorShuttles.Count == 0)
           return;

       using var scope = _scopeFactory.CreateScope();
       var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
       var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

       var queuedTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Queued, null, 200, ct);
       var executingTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Executing, null, 200, ct);
       var busyOrAuxShuttles = _activeTasks.Values
           .Select(c => c.AssignedShuttleId)
           .ToHashSet(StringComparer.OrdinalIgnoreCase);

       foreach (var t in queuedTasks.Concat(executingTasks))
       {
           if (IsDeviceAuxiliaryTask(t.Type) && !string.IsNullOrWhiteSpace(t.OrderNo))
               busyOrAuxShuttles.Add(t.OrderNo);
       }

       var blockedCargo = await LoadBlockedCargoCellsAsync(scope.ServiceProvider, ct);
       var claimedStandbyThisTick = new HashSet<GridCoord>();
       var utcNow = BeijingTime.FromDateTimeOffset(_timeProvider.GetUtcNow());
       var createdAny = false;

       foreach (var shuttleId in _pendingLeaveConveyorShuttles.ToArray())
       {
           if (busyOrAuxShuttles.Contains(shuttleId) || _suppressedAutoLeaveConveyorShuttles.Contains(shuttleId))
               continue;

           var state = _stateStore.TryGet(shuttleId);
           if (state is null || !state.IsConnected || !state.HasReported || state.Position is not GridCoord pos)
               continue;

           var conveyor = topology.TryGetConveyorAt(pos);
           if (conveyor is null || state.InHoist || state.IsLoaded || state.State is DeviceRunState.Fault or DeviceRunState.Offline)
           {
               _pendingLeaveConveyorShuttles.Remove(shuttleId);
               _notifiedConveyorStandbyUnavailable.Remove(shuttleId);
               continue;
           }

           if (state.State != DeviceRunState.Idle)
               continue;

           var occupiedByOthers = _reservations.GetOccupiedCellsByOthers(shuttleId);
           var physicalByOthers = _reservations.GetPhysicalCellsByOthers(shuttleId);
           var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);
           var occupiedConveyors = _reservations.GetOccupiedConveyorCoords(topology);
           occupiedConveyors.Remove(pos);

           var otherShuttlesOnSameLayer = CollectOtherActiveShuttlesOnLayer(topology, pos.Layer, shuttleId);
           var standbyCoord = StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord(
               topology,
               _routePlanner,
               pos,
               occupiedByOthers,
               physicalByOthers,
               occupiedStations,
               occupiedConveyors,
               claimedStandbyThisTick,
               otherShuttlesOnSameLayer,
               blockedCargo);

           if (!standbyCoord.HasValue)
           {
               if (_notifiedConveyorStandbyUnavailable.Add(shuttleId))
               {
                   _logger.LogWarning(
                       "穿梭车 {DeviceId} 完成出库停留在输送线 {ConveyorId}，第 {Layer} 层暂无不阻断输送线的安全待命格，原地等待重试",
                       shuttleId, conveyor.DeviceId, pos.Layer);
               }
               continue;
           }

           claimedStandbyThisTick.Add(standbyCoord.Value);
           _notifiedConveyorStandbyUnavailable.Remove(shuttleId);
           _pendingLeaveConveyorShuttles.Remove(shuttleId);

           var standbyCode = WcsGridTopology.FormatLocationCode(
               standbyCoord.Value.Row, standbyCoord.Value.Column, standbyCoord.Value.Layer);
           var taskNo = $"LCV-{utcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
           var task = new TransferTask(
               taskNo,
               TransferTaskType.LeaveConveyor,
               LeaveConveyorTaskPriority,
               conveyor.DeviceId,
               standbyCode,
               orderNo: shuttleId);
           await taskRepo.AddAsync(task, ct);
           await uow.SaveChangesAsync(ct);
           createdAny = true;

           _logger.LogInformation(
               "穿梭车 {DeviceId} 完成出库任务，已生成驶离输送线任务 {TaskNo}：{ConveyorId} -> {StandbyCode}",
               shuttleId, taskNo, conveyor.DeviceId, standbyCode);
       }

       if (createdAny)
           _clientManager.PostWakeup("ConveyorLeave");
   }
   ```
   并新增复用的辅助方法 `CollectOtherActiveShuttlesOnLayer(WcsGridTopology topology, int layer, string excludeShuttleId)`（同时供 Task 6 让道逻辑复用）。

- [ ] **Step 4: 运行单元测试与真实 TCP E2E 验证通过**

Run (with `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "OutboundAutoConfirm_CompletedOnConveyor|OutboundManualConfirm_WaitingPickup_StillLeavesConveyor|OutboundCompleted_WithQueuedRestoreOrLowBattery|OutboundCompleted_NoSafeStandbyAvailable|RealTcp_OutboundCompleted_ShuttleLeavesConveyor|RealTcp_ChargingShuttleExceedsInterruptibleThreshold|OutboundManualConfirm_FreesShuttleImmediately"
```
Expected: 全部 PASS。

- [ ] **Step 5: Commit**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs
git commit -m "feat(wcs): automatically leave conveyor to reachable standby cell after outbound completion"
```

---

### Task 6: 刚触发冲突等待即刻识别挡路空闲无载货穿梭车并自动生成让道任务（问题 4 引擎接入）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs:685-705`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs:185-204`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:670-703,1385-1452,1810-1965,2030-2050`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`

**Interfaces:**
- Consumes: `StandbyAndYieldEvaluator.SelectSafeYieldCoord`、`SpaceReservationManager.TryGetCellHolder`、`TransferTaskType.Yield`
- Produces:
  - `SpaceReservationManager.HasWindowReservation(string deviceId) : bool`
  - `TaskExecutionContext.YieldTriggerCount`、`ActiveYieldTaskId`、`ActiveYieldShuttleId`、`FailedYieldBlockerIds`、`LastYieldProbeAt`
  - `WcsEngine.TryTriggerImmediateIdleShuttleYieldAsync(...)`：在刚进入冲突等待（`RecordWaitingAsync`）时立即探测路径首个障碍物，仅对「同层在线已上报、空闲无载货非轿厢、不持移动窗口且无活跃/排队任务的真实穿梭车」生成高优先级 `Yield`（`Priority = 100`，编号前缀 `YLD-`）让道任务；**不重置冲突等待计时器**，让道异常时仍按既有超时改道重试与 `REROUTE_LIMIT_EXCEEDED` 失败流程转人工介入

- [ ] **Step 1: 在 `SpaceReservationManagerTests.cs`、`WcsEngineTests.cs` 与 `WcsSimulatorEndToEndTests.cs` 编写失败测试**

1. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs` 新增 `HasWindowReservation_DistinguishesPhysicalOnlyFromActiveMoveWindow`：验证仅有 `Physical` 占位返回 `false`，持有 `Window` 前瞻格返回 `true`，`ReleaseUnusedWindow` 后恢复 `false`。
2. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` 新增 6 个单元测试：
   - `ConflictWait_BlockedByIdleUnloadedTasklessShuttle_ImmediatelyCreatesYieldTaskWithoutWaitingTimeout`：
     - 窄通道布局，`SHUTTLE-01` 执行任务（`WaitTimeoutSeconds = 60, RerouteLimit = 1`），无任务空闲空载的 `SHUTTLE-02` 停在通道中间挡路，周围含提升机井道口、提升机等候格、充电桩入口与一处安全侧向过道/空库位。
     - **不推进等待超时时钟（`t = 0s` 刚触发冲突等待）**：断言 WCS **立即**为 `SHUTTLE-02` 生成 `TransferTaskType.Yield` 任务并下发移动至安全格（非路径格、非提升机井道/等候格、不封堵充电桩/输送线）；`SHUTTLE-02` 让道完成后 `SHUTTLE-01` 立刻恢复行驶并完成原任务（全程 `RerouteCount == 0`）。
   - `ConflictWait_YieldShuttleFailsOrStuck_WaitTimerKeepsTickingAndFailsOriginalTaskOnRerouteLimit`：
     - `SHUTTLE-02` 刚触发冲突等待即生成 `Yield` 任务；随后模拟 `SHUTTLE-02` 执行 `Yield` 失败（如设备故障或步骤超时）仍占在原格。
     - 断言不再重复刷 `Yield` 任务，且 `SHUTTLE-01` 的冲突等待计时器保持正常推进：推进超时达 `RerouteLimit = 1` 后，原任务按既有机制以 `REROUTE_LIMIT_EXCEEDED` 失败转人工介入。
   - `ConflictWait_IdleUnloadedShuttleParkedOnTargetCell_ImmediatelyYieldsAndFailsIfYieldCannotClear`：
     - 场景 A：空闲无载货无任务的 `SHUTTLE-02` 直接停在 `SHUTTLE-01` 的目标格上 -> 刚进入冲突等待即刻生成 `Yield` 移离目标格，`SHUTTLE-01` 顺利到达。
     - 场景 B：若 `SHUTTLE-02` 让道失败（或无安全让道格）仍滞留目标格 -> 目标格被占保护不再无限死等，推进超时达上限后原任务以 `REROUTE_LIMIT_EXCEEDED` 失败转人工介入。
   - `ConflictWait_BlockedByLoadedShuttle_DoesNotYieldAndFailsOnRerouteLimit`：
     - 挡路的 `SHUTTLE-02` 虽 `State == Idle` 且无任务，但 `IsLoaded == true`（载货）；断言刚冲突时**不生成 `Yield` 任务**，超时重试达上限后以 `REROUTE_LIMIT_EXCEEDED` 失败。
   - `ConflictWait_BlockedByChargingOrBusyOrWindowHoldingShuttle_DoesNotYield`：
     - 挡路的 `SHUTTLE-02` 处于 `Charging`、或正在执行活跃任务、或持有 `Window` 预约；断言**不生成 `Yield` 任务**。
   - `ConflictWait_IdleBlockerHasNoSafeYieldCell_DoesNotCreateIllegalYieldAndFailsOnRerouteLimit`：
     - 挡路的 `SHUTTLE-02` 空闲无载货无任务，但周围邻格均为提升机井道/等候格或会封死充电桩/输送线，无任何合法安全让道格；断言**不生成非法 `Yield`**，等待超时重试达上限后原任务以 `REROUTE_LIMIT_EXCEEDED` 失败转人工介入。
3. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs` 新增 2 个真实 TCP 端到端测试：
   - `RealTcp_TwoLevelBlindAlleyClearanceAndRestore_ExecutesStrictlySerialized`：真实模拟器双车 + 2 层阻挡深巷道出库，验证两笔清障严格由外到里串行完成、出库完成且自动驶离输送线、两笔恢复严格由里到外串行完成且数据库库位/容器终态完全正确。
   - `RealTcp_ConflictWait_IdleUnloadedShuttleImmediatelyYieldsAndUnblocksWorkingShuttle`：真实模拟器双车同层窄通道（**保持默认 `WaitTimeoutSeconds = 60, RerouteLimit = 1`**），`SHUTTLE-02` 空闲空载堵住通道，`SHUTTLE-01` 执行移库刚触发冲突等待即刻触发 `Yield` 让道并在数秒内（远小于 60s）完成任务闭环！

- [ ] **Step 2: 运行新增单测验证失败**

Run (with `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "HasWindowReservation_DistinguishesPhysicalOnlyFromActiveMoveWindow|ConflictWait_BlockedByIdleUnloadedTasklessShuttle|ConflictWait_YieldShuttleFailsOrStuck|ConflictWait_IdleUnloadedShuttleParkedOnTargetCell|ConflictWait_BlockedByLoadedShuttle|ConflictWait_BlockedByChargingOrBusyOrWindowHoldingShuttle|ConflictWait_IdleBlockerHasNoSafeYieldCell"
```
Expected: FAIL（`HasWindowReservation` 与即时让道逻辑尚未实现）。

- [ ] **Step 3: 实现 `SpaceReservationManager.HasWindowReservation`、`ExecutionStage.cs` 与 `WcsEngine.cs` 刚冲突即时让道逻辑**

1. 修改 `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs`：新增
   ```csharp
   /// <summary>判断指定设备当前是否持有移动前瞻窗口（Window）预约。</summary>
   public bool HasWindowReservation(string deviceId)
   {
       if (string.IsNullOrWhiteSpace(deviceId))
           return false;

       lock (_gate)
       {
           return _reservations.Values.Any(e =>
               e.Resource.Type == ReservationResourceType.Cell
               && e.Kind == ReservationKind.Window
               && string.Equals(e.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
       }
   }
   ```
2. 修改 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs` 的 `TaskExecutionContext`：
   ```csharp
   /// <summary>本次任务已触发空闲车让道的累计次数（防死循环上限保护）。</summary>
   public int YieldTriggerCount { get; set; }

   /// <summary>当前正在等待完成的让道任务主键。</summary>
   public long? ActiveYieldTaskId { get; set; }

   /// <summary>当前正在让道的挡路空闲穿梭车编号。</summary>
   public string? ActiveYieldShuttleId { get; set; }

   /// <summary>当前等待周期内让道失败过的挡路穿梭车集合（防止异常让道车无限重刷，交由正常超时重试失败兜底）。</summary>
   public HashSet<string> FailedYieldBlockerIds { get; } = new(StringComparer.OrdinalIgnoreCase);

   /// <summary>最近一次探测让道目标失败的时间戳（用于无安全格时轻量节流，避免每 200ms 高频查询）。</summary>
   public DateTimeOffset? LastYieldProbeAt { get; set; }
   ```
3. 修改 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`：
   - 新增常量：
     ```csharp
     private const int YieldTaskPriority = 100;
     private const int MaxYieldTriggersPerTask = 3;
     private static readonly TimeSpan YieldProbeCooldown = TimeSpan.FromSeconds(1);
     ```
   - 在 `AdvanceMoveSessionOnStepCompleted`（被堵车成功前进一步 `session.RemainingPath.RemoveAt(0)` 之后）重置本轮让道状态：
     ```csharp
     ctx.ActiveYieldTaskId = null;
     ctx.ActiveYieldShuttleId = null;
     ctx.FailedYieldBlockerIds.Clear();
     ctx.LastYieldProbeAt = null;
     ```
   - 在 `AdvanceShuttleMoveTowardAsync` 进入冲突等待的 2 处核心位置（`RecordWaitingAsync` 之后、`TryHandleMoveWaitTimeoutAsync` 之前，以及改道后首次窗口冲突 `RecordWaitingAsync` 之后），调用：
     ```csharp
     await TryTriggerImmediateIdleShuttleYieldAsync(ctx, move, currentCoord, now, ct);
     ```
     并在 `ProcessHoistTransferStageAsync` 的 `WaitingLiftAcquire` / `ExitingHoist` 当 `TryAcquireTargetExitForHoistAsync` 失败记录等待后，也调用同一即时让道逻辑（以 `[hoist.TargetExitCoord]` 为受阻路径，若目标层出梯格被同层空闲无载货无任务穿梭车占住则立即让出）。
     **关键不变式**：`TryTriggerImmediateIdleShuttleYieldAsync` 绝不修改或重置 `ctx.ResourceWaitSince`，保证等待超时计时持续正常推进！
   - 在 `TryHandleMoveWaitTimeoutAsync` 中（第 2033–2043 行目标格物理被占保护）：
     ```csharp
     if (otherPhysical.Contains(move.Target) && (targetInWindow || manhattanToTarget <= lookaheadCount))
     {
         // 若占用目标格的是“可让道的空闲无载货无任务穿梭车”或“本次已让道失败的挡路车”，不得无限重置计时器，
         // 应允许正常累计改道失败直至达上限失败转人工介入
         var targetHolderUnblockableByWait = _reservations.TryGetCellHolder(move.Target, out var targetHolderId)
             && !string.IsNullOrWhiteSpace(targetHolderId)
             && !string.Equals(targetHolderId, move.ShuttleId, StringComparison.OrdinalIgnoreCase)
             && (ctx.FailedYieldBlockerIds.Contains(targetHolderId)
                 || await IsEligibleIdleYieldShuttleAsync(topology, targetHolderId, currentCoord.Layer, ct));

         if (!targetHolderUnblockableByWait)
         {
             ctx.ResourceWaitSince = now;
             return MoveTimeoutOutcome.NotHandled;
         }
     }
     ```
     **保留第 2146–2152 行既有改道超限失败逻辑完全不变**：
     ```csharp
     if (_options.FailTaskWhenRerouteLimitExceeded
         && rerouteLimit > 0
         && ctx.RerouteFailureCount >= rerouteLimit)
     {
         await FailStepAndTaskAsync(ctx, "REROUTE_LIMIT_EXCEEDED", detail, ct);
         return MoveTimeoutOutcome.NotHandled;
     }
     ```
   - 实现 `TryTriggerImmediateIdleShuttleYieldAsync` 与 `IsEligibleIdleYieldShuttleAsync`：
     1. 若 `ctx.TaskType == TransferTaskType.Yield`（禁止级联让道）直接返回。
     2. 若 `ctx.ActiveYieldTaskId.HasValue`：从 DB 查询该让道任务状态：
        - 仍为 `Queued` 或 `Executing` -> 直接返回（不重复创建，等待计时器继续正常走）；
        - 已 `Failed` 或 `Cancelled` -> 将 `ctx.ActiveYieldShuttleId` 加入 `ctx.FailedYieldBlockerIds`，清空 `ActiveYieldTaskId`/`ActiveYieldShuttleId` 并返回（后续不再对该异常车重复创建让道，交由正常超时重试失败兜底）；
        - 已 `Completed` -> 清空 `ActiveYieldTaskId`/`ActiveYieldShuttleId` 继续向下检查是否还有新的挡路空闲车。
     3. 若 `ctx.YieldTriggerCount >= MaxYieldTriggersPerTask` 直接返回。
     4. 若 `ctx.LastYieldProbeAt.HasValue && now - ctx.LastYieldProbeAt.Value < YieldProbeCooldown` 直接返回（避免无安全格时每 200ms 重复查库与寻路）。
     5. 获取被堵车意图路径 `intendedPath`：优先 `ctx.ActiveMoveSession.RemainingPath`（非空且起点为 `currentCoord`），否则加载 `blockedCargo` 与 `occupiedStations` 后用 `_routePlanner.FindPath(..., dynamicAvoidCells: null, preferConflictFree: false, allowFallbackOnDynamicBlock: true, allowHoistAccess: false)` 计算静态最短路；若为空直接返回。
     6. 按序遍历 `intendedPath.Skip(1)` 找到首个 `_reservations.TryGetCellHolder(c, out var holderId)` 且 `holderId != move.ShuttleId` 的 `blockerId`；若未找到或 `ctx.FailedYieldBlockerIds.Contains(blockerId)` 直接返回。
     7. 校验 `blockerId`：
        - 先检查 DB 中是否已有归属 `blockerId` 的 `Queued`/`Executing` `TransferTaskType.Yield` 任务：若有，绑定 `ctx.ActiveYieldTaskId = existingYield.Id`、`ctx.ActiveYieldShuttleId = blockerId` 返回（复用已有让道任务不重复创建）；
        - 否则调用 `IsEligibleIdleYieldShuttleAsync(topology, blockerId, currentCoord.Layer, ct)`：确认 `blockerId` 属于 `topology.GetShuttles()`、`IsConnected && HasReported && State == DeviceRunState.Idle && !IsLoaded && !InHoist`、`Position.Layer == currentCoord.Layer`、不在 `_activeTasks.Values`、`!_reservations.HasWindowReservation(blockerId)`、且 DB 中不存在归属 `blockerId` 的 `Queued`/`Executing` 辅助任务或最近步骤指向该车的在途任务；任一不满足直接返回。
     8. 调用 `StandbyAndYieldEvaluator.SelectSafeYieldCoord(...)` 计算安全让道目标格（传入 `blockedTaskPathCells = intendedPath.ToHashSet()`、双方物理占位、本层其他活跃穿梭车与 `blockedCargo`）；若返回 `null`，记录 `ctx.LastYieldProbeAt = now` 并返回（原任务继续正常等待计时）。
     9. 创建 `TransferTask`：
        - `taskNo = $"YLD-{utcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}"`
        - `type = TransferTaskType.Yield`
        - `priority = YieldTaskPriority`（100）
        - `sourceCode = WcsGridTopology.FormatLocationCode(blockerCoord.Row, blockerCoord.Column, blockerCoord.Layer)`
        - `targetCode = WcsGridTopology.FormatLocationCode(yieldCoord.Value.Row, yieldCoord.Value.Column, yieldCoord.Value.Layer)`
        - `orderNo = blockerId`
        - 同步向原任务写入 `TaskEvent(ctx.TaskId, TaskEventType.Reroute, $"触发冲突等待，检测到空闲无载货穿梭车 {blockerId} 占道，已立即生成让道任务 {taskNo}（{sourceCode} -> {targetCode}）")` 并 `SaveChangesAsync`。
     10. 更新 `ctx.YieldTriggerCount++`、`ctx.ActiveYieldTaskId = yieldTask.Id`、`ctx.ActiveYieldShuttleId = blockerId`、`ctx.LastYieldProbeAt = null`，`_pendingLeaveConveyorShuttles.Remove(blockerId)`，调用 `_clientManager.PostWakeup("YieldTaskCreated")`（注意：**严禁重置 `ctx.ResourceWaitSince`**，且本拍紧随其后的 `DispatchQueuedTasksAsync` 将立即派发该 `Yield` 任务！）。

- [ ] **Step 4: 运行全量后端与前端回归测试**

Run (with `BypassSandbox: true`):
```powershell
dotnet build WcsDemoSolution/WcsDemoSolution.sln -p:UseSharedCompilation=false -m:1; if ($LASTEXITCODE -eq 0) { dotnet ef migrations has-pending-model-changes --no-build --project WcsDemoSolution/src/WcsDemo.Infrastructure --startup-project WcsDemoSolution/src/WcsDemoWebApi }
```
```powershell
dotnet test WcsDemoSolution/WcsDemoSolution.sln --no-build
```
```powershell
Set-Location WcsDemoSolution/src/WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run build }; if ($LASTEXITCODE -eq 0) { npm run test }
```
Expected: 全部后端项目测试与前端 Vitest 测试 100% 全绿，0 失败、0 跳过、EF Core 无未生成迁移差异、构建 0 警告 0 错误。

- [ ] **Step 5: Commit**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs
git commit -m "feat(wcs): immediately yield idle unloaded blocking shuttle on conflict wait with normal timeout fallback"
```

---

## 收尾同步清单（合并至 `main` 后执行）

- [ ] 更新 `WcsDemoSolution/docs/progress.md`：记录本次 4 项修复交付摘要、偿还阶段 7 延后技术债（缓冲位 ID 精确映射）、最新前后端全量测试数与关键裁决。
- [ ] 更新 `CLAUDE.md`：同步「当前阶段」交付要点与最新全量测试数。
