# 阶段 9：输送线边界出入口重构、单层多充电桩与画布拖拽平移实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 彻底解决实测发现的三项核心问题：（1）将输送线重塑为只能放置在网格边界的仓库出入口特殊格，与提升机完全解耦，打通「入库绑定输送线入口 → 输送线动作落货至输送线格 → 穿梭车前往取货入库」与「出库自动分配输送线 → 穿梭车放货至输送线格 → 输送线送出货物消失 → 自动/手动确认搬离释放输送线位（默认自动）」全链路；（2）为建模器画布与实时监控地图添加平滑的左键拖拽平移、`pan` 抓手工具、`Space + 拖拽` 与以鼠标/中心为锚点的缩放；（3）放开单层仅限 1 个充电桩的限制，全栈支持单层放置多个充电桩并按最近空闲桩智能调度。

**Architecture:** 遵循项目既有模块化单体与零外向依赖方向（`Domain/Contracts` 零依赖；`Wms`/`Infrastructure` 依赖 `Domain`；`Wcs` 依赖 `Domain + Contracts`；`DeviceSimulator` 依赖 `Contracts`；`Web` 复用 `WarehouseCanvas.vue`）。全计划按风险与依赖拆分为 **4 个可独立验收的子阶段（9.1 画布平移 → 9.2 领域/数据库迁移/模拟器 → 9.3 WMS/WCS 服务端全链路 → 9.4 前端建模/业务/大屏适配）共 10 个 Task**：数据库结构变更收口为单次 EF Core 迁移；输送线自动分配抽象为策略接口 `IConveyorAllocationStrategy`（与 `ILocationAllocationStrategy` 对称）；出库手动确认搬离通过 `TransferTaskStatus.WaitingPickup` 持久化态 + `SpaceReservationManager` `ConveyorPort` 独占预约 + `WcsEngine` 统一单循环事件通道实现零竞态闭环。

**Tech Stack:** .NET 10 / ASP.NET Core Web API / EF Core 9.0.23 + Pomelo 9.0.0（MySQL 8）/ SignalR / xUnit；Vue 3 + TypeScript + Vite 5.4 + Element Plus + Pinia + Konva.js + Vitest 2.1。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（阶段 9 修订需求以本计划及用户 2026年12月01日 实测反馈为准，合并收尾时同步修订设计文档与 `progress.md` / `CLAUDE.md`）。

## Global Constraints

- **依赖方向不可破坏**：`WcsDemo.Domain` 与 `WcsDemo.Contracts` 零外部项目依赖；`WcsDemo.Wms` 不引用 `WcsDemo.Wcs` 或 `WcsDemo.Infrastructure`；`WcsDemo.DeviceSimulator` 只引用 `WcsDemo.Contracts`。
- **枚举序列化与数据库规范**：API 与协议 JSON 统一 `JsonStringEnumConverter(allowIntegerValues: false)`（PascalCase 字符串，拒绝整数）；数据库中所有枚举（`GridCellKind`、`TransferTaskStatus`、`TaskEventType`）继续存 `varchar(32)`，`GridDirection` 位掩码存 `int`。
- **Windows / PowerShell 构建与测试约定**：沙箱 `dotnet build` 附带 `-p:UseSharedCompilation=false -m:1`；`dotnet test` 使用 `BypassSandbox: true`；`dotnet ef migrations add` / `has-pending-model-changes` 前先全量编译再加 `--no-build`，且必须在独立 `git worktree` 中执行。
- **中文约定**：所有代码注释、领域异常提示、前端文案、日志均使用中文；日期格式 `YYYY年MM月DD日`。
- **兼容与可扩展性**：
  - 输送线格（`Conveyor`）与输送线设备（`DeviceKind.Conveyor`）**只能放置在第一层（`Layer == 1`）的网格边界位置**（`Row == 1 || Row == Rows || Column == 1 || Column == Columns`），且二者双向一对一绑定；前后端（Simulator / WMS / 前端建模器）均强制校验。
  - 输送线当前默认双向可用（可作入库口也可作出口），通过 `IConveyorAllocationStrategy` 策略扩展，未来若需区分仅入库口/仅出库口或加权负载均衡仅需扩展策略与字段。
  - 出库搬离确认默认自动确认（`AutoConfirmOutboundPickup = true`），保证不改动现有默认演示流程；切为手动（`false`）后不占用穿梭车，仅锁定 `ConveyorPort` 直至人工确认。
  - 充电桩由「每层恰好 1 个」放宽为「每层至少 1 个（`>= 1`）」，自动编号改为坐标级 `CHG-L{layer}-R{row}-C{col}`（兼容已有手工编号 `CHG-L1`）。
  - 保持现有离线全量测试（后端 460 + 前端 130）回归通过并补齐新功能单元测试与集成测试。

---

## 阶段划分与文件映射总览

### 子阶段路线图

| 子阶段 | 覆盖问题 | 包含 Task | 独立验收里程碑 |
|---|---|---|---|
| **阶段 9.1（前端画布交互）** | 问题 2：画布与地图拖拽平移 | Task 1 ～ Task 2 | 纯前端零后端依赖；建模器与监控大屏均可任意拖拽平移与中心/指针缩放；`npm run typecheck / lint / test / build` 全绿 |
| **阶段 9.2（数据模型与模拟器）** | 问题 3 + 问题 1 底层 | Task 3 ～ Task 4 | Domain + 单次 EF 迁移（含 Up/Down & 零漂移校验）+ 模拟器边界/载货/多桩升级；相关项目编译与单测全绿 |
| **阶段 9.3（WMS / WCS / WebApi）** | 问题 3 + 问题 1 服务端 | Task 5 ～ Task 8 | 布局校验、可达性与清障、入库绑定、出库自动分配、多桩并发调度、WCS 解耦编排、手动/自动确认搬离与重启恢复；后端全量单测 + 集成测试全绿 |
| **阶段 9.4（前端建模与业务闭环）** | 问题 3 + 问题 1 前端 + 收尾 | Task 9 ～ Task 10 | 建模器输送线格与多桩绘制校验、入库绑定、出库显示、设置开关、监控大屏/任务/设备确认搬离；前后端全量测试全绿并更新 `progress.md` / `CLAUDE.md` |

### 文件变更总表

- **前端画布（阶段 9.1）**：
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/geometry.ts`（新增 `zoomViewportAroundPoint` 与 `PAN_DRAG_THRESHOLD_PX`）
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/renderer.ts`（`canDrag` 与 `monitor`/`pan` 下设备事件隔离）
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue`（左键拖拽平移、点击阈值、Space 临时抓手、window 捕获、O(1) `setViewport`、指针/中心缩放、动态光标）
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue`（新增 `pan` 抓手工具按钮）
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts`（`EditorTool` 扩展 `'pan'`）
  - Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/geometry.spec.ts`、`WarehouseCanvas.spec.ts`
- **领域与持久化（阶段 9.2 - Task 3）**：
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Layout/GridCellKind.cs`（新增 `Conveyor`）
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Layout/SimulationSetting.cs`（新增 `AutoConfirmOutboundPickup`，默认 `true`）
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wms/InboundOrder.cs`（新增 `SourceConveyorId` 与 `BindConveyor`）
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wms/OutboundOrderLine.cs`（新增 `TargetConveyorId` 与 `AssignConveyor`）
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskStatus.cs`、`TransferTask.cs`、`TaskEventType.cs`（新增 `WaitingPickup` 状态与 `MarkWaitingPickup()` / `ConfirmPickup()`）
  - Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Configurations/LayoutConfigurations.cs`、`OrderConfigurations.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/LayoutRepository.cs`、`TaskRepositories.cs`
  - Create: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Migrations/<Timestamp>_AddConveyorPortsAndMultiChargingStations.cs`（+ `.Designer.cs` + `WcsDbContextModelSnapshot.cs`）
- **设备模拟器（阶段 9.2 - Task 4）**：
  - Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Layout/GridCellType.cs`、`LayoutValidator.cs`、`GridMap.cs`、`GridMapBuilder.cs`、`layout.json`
  - Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs`、`ConveyorSimulator.cs`、`ShuttleSimulator.cs`、`DeviceFactory.cs`
- **WMS 与 WebApi（阶段 9.3 - Task 5 & 6）**：
  - Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/WmsLayoutValidator.cs`、`WcsDemo.Wms/Grid/WmsGridGraph.cs`、`ReachabilityService.cs`、`DefaultLocationAllocationStrategy.cs`、`ILocationAllocationStrategy.cs`、`LocationService.cs`
  - Create: `WcsDemoSolution/src/WcsDemo.Wms/Services/IConveyorAllocationStrategy.cs`、`DefaultConveyorAllocationStrategy.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs`、`InboundService.cs`、`OutboundService.cs`、`SettingsService.cs`、`WmsTaskCompletionCallback.cs`
  - Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/InboundOrdersController.cs`、`OutboundOrdersController.cs`、`SettingsController.cs`、`TasksController.cs`、`DevicesController.cs`
- **WCS 引擎（阶段 9.3 - Task 7 & 8）**：
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Topology/WcsGridTopology.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/ReservationResourceKey.cs`、`SpaceReservationManager.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs`、`ExecutionStage.cs`、`TransferTaskOrchestrator.cs`、`WcsEngine.cs`、`IWcsEngineControl.cs`、`IWcsControlService.cs`、`WcsControlService.cs`
- **前端建模器、业务页与监控大屏（阶段 9.4 - Task 9 & 10）**：
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/layout.ts`、`wms.ts`、`wcs.ts`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/api/orders.ts`、`tasks.ts`、`devices.ts`、`settings.ts`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutValidator.ts`、`layoutTemplates.ts`、`formatters.ts`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts`、`devices.ts`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/types.ts`、`renderer.ts`、`WarehouseCanvas.vue`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue`、`PropertyInspector.vue`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/SimulationSettingsDialog.vue`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/InboundOrdersView.vue`、`OutboundOrdersView.vue`、`LiveMonitorView.vue`、`TasksView.vue`、`DevicesView.vue`

---

## 阶段 9.1：画布与仓库地图拖拽平移（问题 2）

### Task 1: 纯几何锚点缩放函数与渲染器事件隔离

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/geometry.ts:1-119`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/renderer.ts:327-605`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/geometry.spec.ts`

**Interfaces:**
- Consumes: `CanvasViewport` (`{ scale, offsetX, offsetY }`), `MIN_SCALE`, `MAX_SCALE`
- Produces:
  - `PAN_DRAG_THRESHOLD_PX = 4`
  - `zoomViewportAroundPoint(viewport: CanvasViewport, nextScale: number, anchorX: number, anchorY: number): CanvasViewport`
  - `WarehouseKonvaRenderer` 在非 `canDrag` 模式下不阻止设备节点 `mousedown` 冒泡，并提供 `wasRecentlyPanned` / 外部回调判定以防拖拽松手误触选中设备

- [ ] **Step 1: 编写锚点缩放单测（先红）**

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/geometry.spec.ts` 新增用例：

```ts
import {
  MAX_SCALE,
  MIN_SCALE,
  PAN_DRAG_THRESHOLD_PX,
  zoomViewportAroundPoint,
} from '../geometry'

describe('zoomViewportAroundPoint', () => {
  it('keeps the world point under the anchor fixed when zooming in and out', () => {
    const vp = { scale: 1, offsetX: 40, offsetY: 20 }
    const anchorX = 240
    const anchorY = 170
    // 缩放前锚点对应世界坐标 (200, 150)
    const zoomed = zoomViewportAroundPoint(vp, 1.5, anchorX, anchorY)
    expect(zoomed.scale).toBe(1.5)
    expect((anchorX - zoomed.offsetX) / zoomed.scale).toBeCloseTo(200, 5)
    expect((anchorY - zoomed.offsetY) / zoomed.scale).toBeCloseTo(150, 5)
  })

  it('clamps scale within [MIN_SCALE, MAX_SCALE] and exposes drag threshold', () => {
    const vp = { scale: 1, offsetX: 0, offsetY: 0 }
    expect(zoomViewportAroundPoint(vp, 10, 100, 100).scale).toBe(MAX_SCALE)
    expect(zoomViewportAroundPoint(vp, 0.05, 100, 100).scale).toBe(MIN_SCALE)
    expect(PAN_DRAG_THRESHOLD_PX).toBeGreaterThanOrEqual(3)
  })
})
```

- [ ] **Step 2: 运行单测确认失败**

Run: `Set-Location WcsDemoSolution\src\WcsDemo.Web; npm test -- src/components/warehouse-canvas/__tests__/geometry.spec.ts`
Expected: FAIL（`zoomViewportAroundPoint` 未导出）

- [ ] **Step 3: 实现 `zoomViewportAroundPoint` 并调整 `renderer.ts` 设备事件隔离**

1. 在 `geometry.ts` 新增导出：

```ts
export const PAN_DRAG_THRESHOLD_PX = 4

/** 围绕容器内某锚点坐标缩放，保持锚点对应的世界坐标不动。 */
export function zoomViewportAroundPoint(
  viewport: CanvasViewport,
  targetScale: number,
  anchorX: number,
  anchorY: number,
): CanvasViewport {
  const clampedScale = Math.max(
    MIN_SCALE,
    Math.min(MAX_SCALE, Number(targetScale.toFixed(2))),
  )
  if (clampedScale === viewport.scale) {
    return viewport
  }
  const worldX = (anchorX - viewport.offsetX) / viewport.scale
  const worldY = (anchorY - viewport.offsetY) / viewport.scale
  return {
    scale: clampedScale,
    offsetX: anchorX - worldX * clampedScale,
    offsetY: anchorY - worldY * clampedScale,
  }
}
```

2. 在 `renderer.ts`：
   - `WarehouseKonvaRenderer` 的 `callbacks` 增加可选判定 `shouldSuppressClick?: () => boolean`。
   - `canInteractWithDevices` 改为 `state.mode === 'monitor' || state.readOnly || state.tool === 'select'`（即 `tool === 'pan'` 时 `deviceLayer.listening(false)`，防止误点或误拖设备）。
   - `group.on('mousedown touchstart', ...)` **仅在 `canDrag === true` 时**调用 `evt.cancelBubble = true` 与 `evt.evt?.stopPropagation?.()`；在监控/只读模式下放行 `mousedown` 冒泡给外层 `.canvas-stage`，使监控大屏从设备图标上方起手也能直接拖拽平移地图！
   - `group.on('click tap', ...)` 中若 `this.callbacks.shouldSuppressClick?.()` 为真则直接返回，避免平移松手时误触发 `onSelectDevice`。

- [ ] **Step 4: 运行前端几何单测与类型检查**

Run: `Set-Location WcsDemoSolution\src\WcsDemo.Web; npm test -- src/components/warehouse-canvas/__tests__/geometry.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }`
Expected: PASS

- [ ] **Step 5: 提交 Task 1**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/geometry.ts WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/renderer.ts WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/geometry.spec.ts
git commit -m "feat(web): add anchor-based canvas zoom geometry and decouple monitor device drag events"
```

---

### Task 2: 画布左键拖拽平移、抓手工具、Space 快捷键与 O(1) 平滑渲染

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts:41-52`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue:15-35`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue:1-460`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts`

**Interfaces:**
- Consumes: Task 1 的 `PAN_DRAG_THRESHOLD_PX`、`zoomViewportAroundPoint`、`WarehouseKonvaRenderer` `shouldSuppressClick`
- Produces:
  - `EditorTool` 新增 `'pan'`（建模器工具栏提供「抓手平移」按钮）
  - `WarehouseCanvas.vue` 支持：
    1. 监控/只读模式与建模器 `select` 模式：左键移动超过 `PAN_DRAG_THRESHOLD_PX` 平移画布，`<= 阈值` 松手触发 `select-cell`
    2. 建模器 `pan` 工具与全局按住 `Space`（非输入控件聚焦态）：任意位置左键拖拽直接平移画布
    3. 继续兼容中键与 `Alt + 拖拽`
    4. 拖拽平移期间绑定 `window` 的 `mousemove`/`mouseup`，仅调用 `renderer.setViewport(viewport.value)`（不触发全量 `redraw()`）
    5. 滚轮以鼠标光标为缩放中心，工具栏 `+/-` 按钮以容器中心为缩放中心
    6. 动态光标类：`is-panning`（`grabbing`）、`is-pan-ready`（`grab`）、默认编辑工具（`crosshair`）

- [ ] **Step 1: 编写 `WarehouseCanvas` 拖拽平移与点击隔离单测（先红）**

在 `WarehouseCanvas.spec.ts` 中新增测试用例（覆盖监控模式左键拖拽平移、小幅点击仍触发 `select-cell`、建模器 `pan` 工具拖拽、按住 `Space` 临时平移、滚轮按鼠标位置缩放）：

```ts
it('pans canvas on left-drag in monitor mode without emitting select-cell', async () => {
  const wrapper = mount(WarehouseCanvas, {
    props: {
      mode: 'monitor',
      rows: 4,
      columns: 6,
      layer: 1,
      cells: [],
      devices: [],
    },
  })
  const stage = wrapper.find('.canvas-stage')
  await stage.trigger('mousedown', { button: 0, clientX: 100, clientY: 100 })
  window.dispatchEvent(new MouseEvent('mousemove', { clientX: 180, clientY: 140 }))
  window.dispatchEvent(new MouseEvent('mouseup', { clientX: 180, clientY: 140 }))
  await nextTick()

  expect(wrapper.emitted('select-cell')).toBeUndefined()
  expect(stage.classes()).not.toContain('is-panning')
})

it('emits select-cell on short left-click within threshold in monitor mode', async () => {
  const wrapper = mount(WarehouseCanvas, {
    props: {
      mode: 'monitor',
      rows: 4,
      columns: 6,
      layer: 1,
      cells: [],
      devices: [],
    },
  })
  const stage = wrapper.find('.canvas-stage')
  await stage.trigger('mousedown', { button: 0, clientX: 120, clientY: 120 })
  window.dispatchEvent(new MouseEvent('mouseup', { clientX: 121, clientY: 121 }))
  await nextTick()

  expect(wrapper.emitted('select-cell')).toHaveLength(1)
})

it('switches cursor to grab when pan tool or spacebar is active', async () => {
  const wrapper = mount(WarehouseCanvas, {
    props: {
      mode: 'editor',
      tool: 'pan',
      rows: 4,
      columns: 6,
      layer: 1,
      cells: [],
      devices: [],
    },
  })
  expect(wrapper.find('.canvas-stage').classes()).toContain('is-pan-ready')
})
```

- [ ] **Step 2: 运行单测确认失败**

Run: `Set-Location WcsDemoSolution\src\WcsDemo.Web; npm test -- src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts`
Expected: FAIL（`select-cell` 在 mousedown 立即发射，`is-pan-ready` 类不存在）

- [ ] **Step 3: 实现 `EditorTool`、工具栏按钮与 `WarehouseCanvas.vue` 平移状态机**

1. `src/stores/layout.ts`：`EditorTool` 联合类型增加 `'pan'`。
2. `src/components/modeler/ModelerToolbar.vue`：在 `tools` 数组 `'select'` 之后新增 `{ id: 'pan', label: '平移', hint: '拖拽移动画布（也支持空格+拖拽）' }`。
3. `src/components/warehouse-canvas/WarehouseCanvas.vue`：
   - 引入响应式状态 `isPanningRef = ref(false)`、`isSpacePressed = ref(false)`，以及延迟判定状态：
     ```ts
     let pendingPan: {
       startX: number
       startY: number
       offsetX: number
       offsetY: number
       clickCell: { row: number; column: number } | null
       immediate: boolean
     } | null = null
     let suppressNextDeviceClick = false
     ```
   - 计算属性 `isPanReady = computed(() => props.mode === 'monitor' || props.readOnly || props.tool === 'pan' || props.tool === 'select' || isSpacePressed.value)`。
   - `handlePointerDown`：
     - 中键、`Alt`、`props.tool === 'pan'` 或 `isSpacePressed.value`：`immediate = true`，立即进入 `isPanningRef = true` 并绑定 `window` 级 `mousemove`/`mouseup`。
     - 左键且（`props.mode === 'monitor' || props.readOnly`）：允许从任意点（含设备上方）进入 `pendingPan`（`immediate = false`，记录 `clickCell`），挂接 `window` 级 `mousemove`/`mouseup`。
     - 左键且 `props.mode === 'editor' && props.tool === 'select'`：若 `renderer?.hasDeviceAt(...)` 为真直接 `return`（交给 Konva 拖拽设备）；否则进入 `pendingPan`（`immediate = false`，记录 `clickCell`），挂接 `window` 级 `mousemove`/`mouseup`。
     - 其他编辑绘制工具保持原有 `connect` / `fill-rect` / `paint-*` / `eraser` 行为不变。
   - `handleWindowMouseMove`：
     - 若 `pendingPan` 存在：计算 `Math.hypot(dx, dy)`，若 `pendingPan.immediate || dist > PAN_DRAG_THRESHOLD_PX`，置 `isPanningRef = true`、`suppressNextDeviceClick = true`，更新 `viewport.value = { ...viewport.value, offsetX: pendingPan.offsetX + dx, offsetY: pendingPan.offsetY + dy }`，**仅调用 `renderer?.setViewport(viewport.value)`**（避免高频重建 Konva 节点）。
   - `handleWindowMouseUp`：
     - 解绑 `window` 监听。
     - 若未进入实际平移（`!isPanningRef.value`）且 `pendingPan && !pendingPan.immediate`，且不是从设备图标点击起手（`!startedOnDevice`），发射 `emit('select-cell', pendingPan.clickCell ? { layer: props.layer, ...pendingPan.clickCell } : null)`。
     - 复位 `pendingPan = null`、`isPanningRef.value = false`，下一宏任务复位 `suppressNextDeviceClick = false`。
   - `zoomBy(delta, anchor?)` 与 `handleWheel(evt)`：使用 `zoomViewportAroundPoint`，滚轮传入 `(evt.clientX - rect.left, evt.clientY - rect.top)`，按钮传入 `(rect.width / 2, rect.height / 2)`，仅调用 `renderer?.setViewport(viewport.value)`。
   - 键盘 `Space` 监听（`onMounted` / `onBeforeUnmount`）：若 `document.activeElement` 为 `INPUT`/`TEXTAREA`/`SELECT` 或 `isContentEditable` 则忽略；否则按下 `Space` 置 `isSpacePressed.value = true` 并 `evt.preventDefault()`，松开置 `false`。
   - 样式：`.canvas-stage.is-pan-ready { cursor: grab; }`、`.canvas-stage.is-panning { cursor: grabbing; }`，画布缩放条旁补简洁提示「拖拽可平移」。

- [ ] **Step 4: 运行阶段 9.1 全量前端验证（里程碑 1）**

Run: `Set-Location WcsDemoSolution\src\WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm test }; if ($LASTEXITCODE -eq 0) { npm run build }`
Expected: 全部 0 错误，Vitest 全绿

- [ ] **Step 5: 提交 Task 2**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts
git commit -m "feat(web): support drag-to-pan, pan tool, spacebar pan, and anchor zoom on warehouse canvas"
```

---

## 阶段 9.2：领域模型、数据库迁移与设备模拟器升级（问题 3 + 问题 1 底层）

### Task 3: Domain 模型扩展、EF Core 唯一索引与字段配置、单次数据库迁移

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Layout/GridCellKind.cs:1-11`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Layout/SimulationSetting.cs:1-135`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wms/InboundOrder.cs:1-65`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wms/OutboundOrderLine.cs:1-44`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskStatus.cs:1-10`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TaskEventType.cs:1-11`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTask.cs:1-141`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/Repositories/ITransferTaskRepository.cs`（新增 `ListByStatusAsync` 或 `ListWaitingPickupAsync`）
- Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Configurations/LayoutConfigurations.cs:67-81`
- Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Configurations/OrderConfigurations.cs:7-72`
- Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/LayoutRepository.cs:93-99`
- Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs`
- Create: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Migrations/<Timestamp>_AddConveyorPortsAndMultiChargingStations.cs`（由 `dotnet ef migrations add` 生成）
- Test: `WcsDemoSolution/tests/WcsDemo.Domain.Tests/`、`WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MigrationTests.cs`

**Interfaces:**
- Consumes: 现有 Domain 聚合与 EF Core 9 配置
- Produces:
  - `GridCellKind.Conveyor`
  - `SimulationSetting.AutoConfirmOutboundPickup`（`bool`，默认 `true`，`Update(...)` 带可选默认参数 `bool autoConfirmOutboundPickup = true` 保持旧调用兼容）
  - `InboundOrder.SourceConveyorId`（`string?`，`InboundOrder(string orderNo, string? sourceConveyorId = null)` + `BindConveyor(string conveyorId)`）
  - `OutboundOrderLine.TargetConveyorId`（`string?` + `AssignConveyor(string conveyorId)`）
  - `TransferTaskStatus.WaitingPickup`、`TaskEventType.WaitingPickup`
  - `TransferTask.MarkWaitingPickup()`（仅 `Outbound` 且 `Executing` 可调用）、`TransferTask.ConfirmPickup()`（`WaitingPickup -> Completed`，写 `FinishedAt`）
  - `ITransferTaskRepository.ListWaitingPickupAsync(CancellationToken ct = default)`
  - `ChargingStations` 索引由 `(LayoutVersionId, Layer)` 改为 `(LayoutVersionId, Layer, Row, Column)`

- [ ] **Step 1: 编写 Domain 状态机与新属性单元测试（先红）**

在 `WcsDemo.Domain.Tests` 中补充测试：
- `InboundOrder` 绑定 `SourceConveyorId`（长度超 32 / 空白抛出 `DomainException`，非 `Created` 状态禁止重绑）。
- `OutboundOrderLine.AssignConveyor("CONVEYOR-01")` 设置 `TargetConveyorId`。
- `TransferTask` 出库任务 `Start() -> MarkWaitingPickup() -> ConfirmPickup()` 合法流转；非出库任务调用 `MarkWaitingPickup()` 抛 `DomainException`；`WaitingPickup` 状态不能再调用 `Start()` 或 `Complete()`（必须通过 `ConfirmPickup()`）。
- `SimulationSetting` 默认 `AutoConfirmOutboundPickup == true`，且 `Update(..., autoConfirmOutboundPickup: false)` 正确落值。
- `GridCellKind.Conveyor` 枚举存在。

- [ ] **Step 2: 运行 Domain 单测确认失败**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Domain.Tests\WcsDemo.Domain.Tests.csproj`（`BypassSandbox: true`）
Expected: FAIL（编译失败，新成员未定义）

- [ ] **Step 3: 实现 Domain 变更与 Infrastructure 配置/仓储**

1. `GridCellKind.cs`：新增 `Conveyor`。
2. `SimulationSetting.cs`：新增 `public bool AutoConfirmOutboundPickup { get; private set; } = true;`；构造与 `Update` / `SetValues` 末尾追加 `bool autoConfirmOutboundPickup = true`。
3. `InboundOrder.cs`：新增 `public string? SourceConveyorId { get; private set; }`，构造增加可选 `string? sourceConveyorId = null`，新增 `public void BindConveyor(string conveyorId)`（校验非空、长度 `<= 32`、状态为 `Created`）。
4. `OutboundOrderLine.cs`：新增 `public string? TargetConveyorId { get; private set; }` 与 `public void AssignConveyor(string conveyorId)`（校验非空、长度 `<= 32`）。
5. `TransferTaskStatus.cs` 新增 `WaitingPickup`；`TaskEventType.cs` 新增 `WaitingPickup`。
6. `TransferTask.cs`：
   ```csharp
   /// <summary>出库输送线动作完成后进入等待人工搬离确认状态。</summary>
   public void MarkWaitingPickup()
   {
       if (Type != TransferTaskType.Outbound)
           throw new DomainException($"仅出库任务可进入等待搬离状态，当前类型：{Type}");
       if (Status != TransferTaskStatus.Executing)
           throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能进入等待搬离");

       Status = TransferTaskStatus.WaitingPickup;
   }

   /// <summary>人工确认已搬离出库货物，释放输送线并完成任务。</summary>
   public void ConfirmPickup()
   {
       if (Status != TransferTaskStatus.WaitingPickup)
           throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能确认搬离");

       Status = TransferTaskStatus.Completed;
       FinishedAt = DateTime.UtcNow;
   }
   ```
7. `LayoutConfigurations.cs`：`ChargingStationConfiguration` 第 75 行由 `builder.HasIndex(x => new { x.LayoutVersionId, x.Layer }).IsUnique();` 改为 `builder.HasIndex(x => new { x.LayoutVersionId, x.Layer, x.Row, x.Column }).IsUnique();`。
8. `OrderConfigurations.cs`：`InboundOrderConfiguration` 配置 `builder.Property(x => x.SourceConveyorId).HasMaxLength(32);`；`OutboundOrderLineConfiguration` 配置 `builder.Property(x => x.TargetConveyorId).HasMaxLength(32);`。
9. `LayoutRepository.cs`：`ListChargingStationsAsync` 排序改为 `.OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)`。
10. `ITransferTaskRepository` & `TaskRepositories.cs`：新增 `ListWaitingPickupAsync(CancellationToken ct = default)`，按 `CreatedAt` 升序查询 `Status == TransferTaskStatus.WaitingPickup`。

- [ ] **Step 4: 生成 EF Core 迁移并更新 `MigrationTests.cs` 验证零漂移与 Up/Down 脚本**

先编译再生成迁移，然后再次编译并校验零漂移：
```powershell
dotnet build WcsDemoSolution\WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
dotnet ef migrations add AddConveyorPortsAndMultiChargingStations --project WcsDemoSolution\src\WcsDemo.Infrastructure --startup-project WcsDemoSolution\src\WcsDemoWebApi --output-dir Persistence/Migrations --no-build
dotnet build WcsDemoSolution\WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
dotnet ef migrations has-pending-model-changes --project WcsDemoSolution\src\WcsDemo.Infrastructure --startup-project WcsDemoSolution\src\WcsDemoWebApi --no-build
```
在 `MigrationTests.cs` 中补充对新迁移 `AddConveyorPortsAndMultiChargingStations` 的断言（校验 Up 脚本包含 `DROP INDEX IX_ChargingStations_LayoutVersionId_Layer`、`CREATE UNIQUE INDEX IX_ChargingStations_LayoutVersionId_Layer_Row_Column`、`SourceConveyorId`、`TargetConveyorId`、`AutoConfirmOutboundPickup`；Down 脚本可逆恢复）。同时在 `LayoutRepositoryTests`（若有）或新建单测中验证同层可持久化 2 个不同坐标的 `ChargingStation`。

- [ ] **Step 5: 运行 Domain 与 Infrastructure 单测并提交**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Domain.Tests\WcsDemo.Domain.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution\tests\WcsDemo.Infrastructure.Tests\WcsDemo.Infrastructure.Tests.csproj }`（`BypassSandbox: true`）
Expected: 离线单测全绿（含零漂移与脚本校验）

```powershell
git add WcsDemoSolution/src/WcsDemo.Domain WcsDemoSolution/src/WcsDemo.Infrastructure WcsDemoSolution/tests/WcsDemo.Domain.Tests WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests
git commit -m "feat(domain,infra): add conveyor port cell/order bindings, pickup confirmation state, and multi-charger migration"
```

---

### Task 4: 设备模拟器升级（输送线边界格、载货交接生命周期、单层多充电桩）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Layout/GridCellType.cs:1-11`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Layout/LayoutValidator.cs:55-90`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Layout/GridMap.cs:1-153`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Layout/GridMapBuilder.cs:125-218`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs:1-110`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs:1-32`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs:39-170`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/DeviceFactory.cs:9-31`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/layout.json:1-57`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/`

**Interfaces:**
- Consumes: `WcsDemo.Contracts.Devices.DeviceStatus`（已有 `IsLoaded` 与 `Position` 字段，**无需破坏协议契约**）
- Produces:
  - `GridCellType.Conveyor`
  - `GridMap.IsConveyor(Position)`、`GridMap.Conveyors`
  - `SimulationWorld.Register(ConveyorSimulator)`、`FindConveyorAt(Position)`、`TryPickupFromConveyor(Position, out ConveyorSimulator?)`、`TryDropToConveyor(Position, out ConveyorSimulator?)`
  - `ConveyorSimulator.IsLoaded`（随入库 `Transfer(from < to)` 置 `true`、穿梭车 `Fetch` 置 `false`、穿梭车 `Store` 置 `true`、出库 `Transfer(from > to)` 置 `false`；覆写 `SnapshotCore()` 上报 `IsLoaded` 与固定 `CurrentPosition`）
  - 边界校验与多充电桩校验（`stations < 1` 报错，同层 2+ 充电桩合法）

- [ ] **Step 1: 编写模拟器单测（先红）**

在 `WcsDemo.DeviceSimulator.Tests` 新增/扩展测试：
1. `LayoutValidator` / `GridMapBuilder`：
   - 同层放置 2 个 `ChargingStation`（不同坐标）通过校验，且 `GridMap.ChargingStations` 包含全部桩位；同层 0 个充电桩仍抛出 `InvalidDataException`。
   - `Conveyor` 格放在内部非边界坐标（如 3×4 网格的 `(L1, R2, C2)`）或放在非第 1 层（如 `(L2, R1, C2)`）均抛出 `InvalidDataException`（提示输送线只能位于第一层网格边界）。
   - `DeviceType.Conveyor` 位于非第 1 层，或与 `GridCellType.Conveyor` 坐标不一一对应时抛出 `InvalidDataException`。
   - 单层无提升机 + 边界 `Conveyor` 布局通过可达性校验（所有 `Location` 从 `Conveyor` 可达）。
2. `ConveyorSimulator` & `ShuttleSimulator` 协同载货流转：
   - 入库：`ConveyorSimulator` 初始 `IsLoaded == false` → 执行 `Transfer(1 -> 6)` 完成后 `IsLoaded == true` 且上报 `StatusReport(IsLoaded: true)` → 再次入库 `Transfer(1 -> 6)` 被拒 `CONVEYOR_OCCUPIED` → 空车 `ShuttleSimulator` 在输送线格 `Fetch` 完成后 `Shuttle.IsLoaded == true` 且 `Conveyor.IsLoaded == false`（并产生输送线 `StatusReport`）→ 空输送线再 `Fetch` 被拒 `CONVEYOR_EMPTY`。
   - 出库：载货 `ShuttleSimulator` 在输送线格 `Store` 完成后 `Shuttle.IsLoaded == false` 且 `Conveyor.IsLoaded == true` → 输送线执行 `Transfer(6 -> 1)` 完成后 `Conveyor.IsLoaded == false`（货物消失并上报 `StatusReport(IsLoaded: false)`）。

- [ ] **Step 2: 运行模拟器单测确认失败**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.DeviceSimulator.Tests\WcsDemo.DeviceSimulator.Tests.csproj`（`BypassSandbox: true`）
Expected: FAIL

- [ ] **Step 3: 实现模拟器边界模型、多充电桩校验与输送线载货交接**

1. `GridCellType.cs`：新增 `Conveyor`。
2. `LayoutValidator.cs`：
   - 移除 `stationLayers.Add(station.Layer)` 的同层唯一限制，改为检查 `(station.Layer, station.Row, station.Column)` 不重复且 `Row`/`Column`/`Layer` 均在网格范围内。
3. `GridMap.cs`：
   - 收集 `Conveyor` 格集合，新增 `public bool IsConveyor(Position pos)` 与 `public IReadOnlyList<Position> ConveyorCells`。
4. `GridMapBuilder.cs`：
   - `ValidateSpecialCells`：将 `if (stations != 1)` 改为 `if (stations < 1) throw new InvalidDataException($"第 {layer} 层至少需要 1 个充电桩，实际 0 个");`；对 `GridCellType.Conveyor` 校验**必须位于第 1 层（`layer == 1`）**、位于边界（`row == 1 || row == rows || column == 1 || column == columns`）且 `Connections != GridConnection.None`。
   - 新增 `ValidateConveyors(grid, devices)`：校验每台 `DeviceType.Conveyor` 设备 `Layer == 1`、位于网格边界、所在 `(1, Row, Column)` 必须为 `GridCellType.Conveyor` 格，且每个 `GridCellType.Conveyor` 格必须绑定恰好一台 `DeviceType.Conveyor` 设备（与 `ValidateHoistAccess` 对称）。
   - `ValidateReachability`：若布局存在 `Conveyor` 设备，执行跨层 BFS（起点 = 全部输送线格，若存在 `Lift` 则到达某提升机任一层 `HoistAccess` 可扩展至该提升机其他全部层 `HoistAccess`），验证全部 `Location` 格均可从输送线空车到达；若布局无 `Conveyor`（仅兼容旧测试），保留原 `HoistAccess` 同层可达逻辑。
5. `SimulationWorld.cs`：
   - 新增 `_conveyorsByPosition`（`Dictionary<Position, ConveyorSimulator>`），`Register(ISimulatedDevice)` 同时登记 `ConveyorSimulator`。
   - 提供 `FindConveyorAt(Position pos)`（返回对应 `ConveyorSimulator?`）。
6. `ConveyorSimulator.cs`：
   - 构造可选接收 `SimulationWorld? world = null`（保持旧单测构造兼容）。
   - 维护 `public bool IsLoaded { get; private set; }` 与 `private bool? _pendingLoadedAfterTransfer;`。
   - `TryPlan`：
     - 解析 `from` / `to`（均 `>= 1`），`isInbound = to > from`，`isOutbound = to < from`。
     - 当 `_world is not null`（接入真实网格世界时）：若 `isInbound && IsLoaded` 抛 `CommandRejectedException("CONVEYOR_OCCUPIED", "输送线格已有货物，不能重复入库")`；若 `isOutbound && !IsLoaded` 抛 `CommandRejectedException("CONVEYOR_EMPTY", "输送线格无货，不能执行出库输送")`。
     - 设置 `_pendingLoadedAfterTransfer = isInbound ? true : isOutbound ? false : null`。
   - `OnCommandFinished(events, succeeded)`：若 `succeeded && _pendingLoadedAfterTransfer is bool nextLoaded`，置 `IsLoaded = nextLoaded`；清空 `_pendingLoadedAfterTransfer`（基类已自动发送 `DeviceStatusChangedEvent(SnapshotCore())`）。
   - 新增 `internal DeviceEvent? SetLoadedFromShuttle(bool loaded)`：供 `ShuttleSimulator` 在输送线格 `Fetch`/`Store` 完成时翻转 `IsLoaded` 并返回一个 `DeviceStatusChangedEvent(SnapshotCore())`（或由 `OnTick`/回调广播，确保 WCS 立即收到输送线最新 `StatusReport`！）。
   - **关键细节**：`ShuttleSimulator` 完成 `Fetch`/`Store` 时产生的 `events` 只广播给穿梭车端口！为了让 WCS 也能**立刻**在输送线自己的 TCP 端口收到 `ConveyorSimulator` 的 `StatusReport`，在 `ConveyorSimulator` 中维护 `private bool _dirtyStatus;` 标志，`SetLoadedFromShuttle(bool loaded)` 置 `IsLoaded = loaded; _dirtyStatus = true;`，并在 `ConveyorSimulator.OnTick` 中检查 `if (_dirtyStatus) { _dirtyStatus = false; events.Add(new DeviceStatusChangedEvent(SnapshotCore())); }`！由于模拟器 tick 间隔仅 100ms，WCS 在 100ms 内通过输送线专属 TCP 会话就会收到精确的 `StatusReport(IsLoaded)`，无需破坏 `DeviceTcpServer` 的端口隔离设计！
   - 覆写 `SnapshotCore()`：`new(DeviceId, DeviceType, State, CurrentPosition, IsLoaded: IsLoaded)`。
7. `ShuttleSimulator.cs`：
   - 在 `TryPlan` 处理 `Fetch` / `Store` 时，通过 `_world?.FindConveyorAt(target)` 检查：
     - `isFetch` 且目标格是输送线格但 `!conveyor.IsLoaded` → 抛 `CommandRejectedException("CONVEYOR_EMPTY", "输送线格当前无货，不能取货")`。
     - `isStore` 且目标格是输送线格但 `conveyor.IsLoaded` → 抛 `CommandRejectedException("CONVEYOR_OCCUPIED", "输送线格已有货，不能放货")`。
   - 在 `OnCommandFinished(events, succeeded)` 成功时：
     - 若目标格存在 `conveyor = _world?.FindConveyorAt(CurrentPosition)`：`isFetch` 调 `conveyor.SetLoadedFromShuttle(false)`，`isStore` 调 `conveyor.SetLoadedFromShuttle(true)`。
8. `DeviceFactory.cs`：`DeviceType.Conveyor => new ConveyorSimulator(spec, parameters, faultInjector, world)`。
9. `layout.json`：将 `CONVEYOR-01` 明确放置在 1 层边界独立格（例如 `row: 3, column: 1, layer: 1`），并将 `(layer: 1, row: 3, column: 1)` 的 `type` 设为 `"Conveyor"`、联通设为 `["North", "East"]`，与 `LIFT-01` `(1, 1)` 彻底分离！同步更新受旧 `layout.json` 坐标影响的模拟器单测断言。

- [ ] **Step 4: 运行阶段 9.2 后端验证（里程碑 2）**

Run: `dotnet build WcsDemoSolution\WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1`
Run: `dotnet test WcsDemoSolution\tests\WcsDemo.DeviceSimulator.Tests\WcsDemo.DeviceSimulator.Tests.csproj`（`BypassSandbox: true`）
Expected: 编译 0 错误，模拟器单测全绿

- [ ] **Step 5: 提交 Task 4**

```powershell
git add WcsDemoSolution/src/WcsDemo.DeviceSimulator WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests
git commit -m "feat(simulator): support boundary conveyor cells with cargo handoff and multi-charger layers"
```

---

## 阶段 9.3：WMS 业务编排、WCS 调度引擎与 WebApi 全链路重构（问题 3 + 问题 1 服务端）

### Task 5: WMS 布局校验、拓扑图与载货可达性/清障升级

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/WmsLayoutValidator.cs:120-405`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Grid/WmsGridGraph.cs:17-244`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/ReachabilityService.cs:22-215`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/ILocationAllocationStrategy.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/DefaultLocationAllocationStrategy.cs:1-96`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/LocationService.cs:29-96`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/WmsLayoutValidatorTests.cs`、`ReachabilityServiceTests.cs`

**Interfaces:**
- Consumes: Task 3 的 `GridCellKind.Conveyor`
- Produces:
  - `WmsLayoutValidator`：充电桩 `>= 1` + 坐标默认编码 `CHG-L{layer}-R{row}-C{col}`；`Conveyor` 格边界校验 + `DeviceKind.Conveyor` 一对一校验 + 输送线起始跨层可达性校验
  - `WmsGridGraph.GetConveyorCoords(int layer)`、`WmsGridGraph.GetAllConveyorCoords()`、`WmsGridGraph.IsConveyorCell(WmsGridCoord)`
  - `IReachabilityService` 新增带输送线坐标的重载（旧签名保留默认参数 `WmsGridCoord? conveyorCoord = null` 保证调用方平滑过渡）：
    - `IsLocationDirectlyReachableForInboundAsync(Location target, WmsGridCoord? conveyorCoord = null, CancellationToken ct = default)`
    - `PlanBatchForInboundOrOutboundAsync(IReadOnlyList<Location> targets, IReadOnlySet<long>? extraBlockedLocationIds = null, IReadOnlyList<WmsGridCoord?>? conveyorCoords = null, CancellationToken cancellationToken = default)`
  - `ILocationAllocationStrategy.AllocateAsync(long itemId, IReadOnlySet<long>? excludedLocationIds = null, WmsGridCoord? sourceConveyorCoord = null, CancellationToken ct = default)`

- [ ] **Step 1: 编写布局校验与跨层/同层输送线可达性单测（先红）**

在 `WcsDemo.Wms.Tests` 补充用例：
1. `WmsLayoutValidatorTests`：
   - 单层放置 2 个 `ChargingStation`（空 code）自动生成互异编码 `CHG-L1-R1-C2`、`CHG-L1-R1-C4` 并校验通过；单层 0 个充电桩抛 `DomainException`。
   - `Conveyor` 格在网格内部非边界位置，或位于非第 1 层（如 `Layer == 2`），抛 `DomainException`（含「第一层」/「边界」文案）。
   - `DeviceKind.Conveyor` 位于非第 1 层、未落在 `GridCellKind.Conveyor` 格上，或存在无设备的孤立 `Conveyor` 格，均抛 `DomainException`。
   - 单层无提升机 + 第 1 层边界 `Conveyor` 布局校验通过。
2. `ReachabilityServiceTests`：
   - **同层入/出库（无提升机）**：输送线在 `(L1, R3, C1)`，目标库位在 `(L1, R2, C2)`，中间 `(L1, R2, C1)` 有阻挡货 → 从输送线格出发规划出清障步骤，完全不依赖 `HoistAccess`。
   - **跨层入/出库**：输送线在 `(L1, R3, C1)`，目标库位在 `(L2, R2, C2)` → 同时校验 L1 `Conveyor -> HoistAccess` 段与 L2 `HoistAccess -> Target` 段，若任一段被阻挡均生成对应楼层的清障步骤！

- [ ] **Step 2: 运行 WMS 测试确认失败**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wms.Tests\WcsDemo.Wms.Tests.csproj`（`BypassSandbox: true`）
Expected: FAIL

- [ ] **Step 3: 实现 `WmsLayoutValidator`、`WmsGridGraph`、`ReachabilityService` 与库位分配适配**

1. `WmsLayoutValidator.cs`：
   - `ValidateSpecialCells`：`stationCount < 1` 抛错；对 `GridCellKind.Conveyor` 校验**必须位于第 1 层（`c.Layer == 1`）**、位于边界（`c.Row == 1 || c.Row == draft.Rows || c.Column == 1 || c.Column == draft.Columns`）且 `c.Connectivity != GridDirection.None`。
   - `ValidateAndNormalizeStations`：自动默认编码改为 `$"CHG-L{c.Layer}-R{c.Row}-C{c.Column}"`；排序改为 `.OrderBy(s => s.Layer).ThenBy(s => s.Row).ThenBy(s => s.Column)`。
   - 新增 `ValidateConveyors(draft, cellLookup, devices)`：检查每个 `DeviceKind.Conveyor` 必须位于第 1 层（`d.Layer == 1`）、边界合法、在 `(1, Row, Column)` 处必为 `GridCellKind.Conveyor`、设备坐标不重复，且每个 `GridCellKind.Conveyor` 格都有唯一 `DeviceKind.Conveyor` 绑定。
   - `ValidateReachability`：若布局含 `DeviceKind.Conveyor`，从所有输送线坐标做空车跨层 BFS（经 `HoistAccess` 跨层跳跃），校验所有 `Location` 均可到达；否则回退原有 `HoistAccess` 校验。
2. `WmsGridGraph.cs`：
   - 收集 `_conveyorByLayer`（`Dictionary<int, List<WmsGridCoord>>`）并公开 `GetConveyorCoords(int layer)`、`GetAllConveyorCoords()`、`IsConveyorCell(WmsGridCoord)`。
3. `ReachabilityService.cs`：
   - 新增私有辅助方法 `PlanForConveyorAndLocation(state, conveyorCoord, target, steps)`：
     - 若 `conveyorCoord is null`：尝试取 `target.Layer` 的 `GetConveyorCoords(target.Layer)`，若无再回退 `GetHoistAccessCoords(target.Layer)`（平滑兼容历史单测）。
     - 若 `conveyorCoord.Layer == target.Layer`（**同层**）：起点 `starts = [conveyorCoord]`，目标 `targetCoord`，单段调用 `PlanSegmentOrThrow`（注意：清障返回缓冲位的可达性锚点同样使用同层可达入口 `[conveyorCoord]` + `GetHoistAccessCoords(layer)` 合并集合，确保同层无提升机时清障也能工作！）。
     - 若 `conveyorCoord.Layer != target.Layer`（**跨层**）：
       - 段 1（输送线层）：从 `[conveyorCoord]` 到任一 `GetHoistAccessCoords(conveyorCoord.Layer)`（若无井道口抛 `DomainException("跨层出入库缺少提升机井道口")`）——取阻挡最少的井道口，对该段执行 `PlanSegmentOrThrow`；
       - 段 2（库位层）：从 `GetHoistAccessCoords(target.Layer)` 到 `targetCoord` 执行 `PlanSegmentOrThrow`。
   - `IsLocationDirectlyReachableForInboundAsync` 同步遵循相同的同层/跨层双段直达校验逻辑。
4. `ILocationAllocationStrategy` / `DefaultLocationAllocationStrategy` / `LocationService`：
   - 增加可选参数 `WmsGridCoord? sourceConveyorCoord = null`（默认 `null`），在 `DefaultLocationAllocationStrategy` 中透传给 `ReachabilityService`；无同 SKU 参考时优先选择与 `sourceConveyorCoord` 同层且距离更近的空库位（同层减少提升机压力，同时保留同 SKU 聚合优先！）。

- [ ] **Step 4: 运行 WMS 布局与可达性测试**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wms.Tests\WcsDemo.Wms.Tests.csproj --filter "FullyQualifiedName~LayoutValidator|FullyQualifiedName~Reachability"`（`BypassSandbox: true`）
Expected: PASS

- [ ] **Step 5: 提交 Task 5**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wms/Services/WmsLayoutValidator.cs WcsDemoSolution/src/WcsDemo.Wms/Grid/WmsGridGraph.cs WcsDemoSolution/src/WcsDemo.Wms/Services/ReachabilityService.cs WcsDemoSolution/src/WcsDemo.Wms/Services/ILocationAllocationStrategy.cs WcsDemoSolution/src/WcsDemo.Wms/Services/DefaultLocationAllocationStrategy.cs WcsDemoSolution/src/WcsDemo.Wms/Services/LocationService.cs WcsDemoSolution/tests/WcsDemo.Wms.Tests
git commit -m "feat(wms): enforce boundary conveyor validation, multi-charger layers, and conveyor-anchored reachability"
```

---

### Task 6: 输送线分配策略、入库绑定、出库自动分配、设置开关与 WebApi 接口

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Wms/Services/IConveyorAllocationStrategy.cs`
- Create: `WcsDemoSolution/src/WcsDemo.Wms/Services/DefaultConveyorAllocationStrategy.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/InboundService.cs:109-218`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/OutboundService.cs:164-230`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/SettingsService.cs`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/InboundOrdersController.cs`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/OutboundOrdersController.cs`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/SettingsController.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/InboundServiceTests.cs`、`OutboundServiceTests.cs`、`ConveyorAllocationStrategyTests.cs`

**Interfaces:**
- Consumes: Task 3 的 `InboundOrder.SourceConveyorId`、`OutboundOrderLine.TargetConveyorId`、`SimulationSetting.AutoConfirmOutboundPickup`；Task 5 的 `WmsGridGraph` 与 `ReachabilityService`
- Produces:
  - `IConveyorAllocationStrategy`：
    ```csharp
    public interface IConveyorAllocationStrategy
    {
        Task<DeviceInstance> AllocateForOutboundAsync(
            Location sourceLocation,
            IReadOnlyDictionary<string, int>? batchAssignedCounts = null,
            CancellationToken ct = default);
    }
    ```
  - `IInboundService.CreateAsync(string? orderNo, IReadOnlyList<OrderLineInput> lines, string? sourceConveyorId = null, string? operatorName = null, CancellationToken ct = default)`
  - `ISettingsService.UpdateSimulationSettingAsync(..., bool autoConfirmOutboundPickup = true, ...)`
  - REST API：
    - `POST /api/v1/inbound-orders` 请求新增 `string? SourceConveyorId`；响应新增 `SourceConveyorId`
    - `OutboundOrderLineResponse` 新增 `string? TargetConveyorId`
    - `GET/PUT /api/v1/settings/simulation` 新增 `bool AutoConfirmOutboundPickup`（默认 `true`）

- [ ] **Step 1: 编写输送线分配策略与出入库服务单测（先红）**

新建 `ConveyorAllocationStrategyTests.cs` 并扩展 `InboundServiceTests.cs` / `OutboundServiceTests.cs`：
1. `DefaultConveyorAllocationStrategy`：
   - 第 1 层存在 2 条输送线 `CONVEYOR-01`、`CONVEYOR-02`：当 `CONVEYOR-01` 已有 2 个在途/待搬离任务而 `CONVEYOR-02` 为 0 → 自动均衡分配给 `CONVEYOR-02`。
   - 负载相同时：1 层源库位分配空车 BFS 距离更近的 1 层输送线；2 层源库位分配「`source -> hoist + hoist(L1) -> conveyor`」综合距离更近的 1 层输送线。
   - 布局无输送线 → 抛 `DomainException("当前布局未配置输送线出入口")`。
2. `InboundServiceTests`：
   - `CreateAsync` 传入合法 `CONVEYOR-02` → `order.SourceConveyorId == "CONVEYOR-02"`，`ReceiveAsync` 生成的任务 `SourceCode == "CONVEYOR-02"`。
   - `CreateAsync` 传入不存在的输送线编号 → 抛 `DomainException`。
   - 布局有 2 条输送线但 `CreateAsync` 未指定 `sourceConveyorId` → 抛 `DomainException("存在多条输送线，请明确绑定入库输送线")`；仅 1 条输送线且省略时自动绑定该唯一输送线。
3. `OutboundServiceTests`：
   - `StartPickingAsync` 自动为每条明细调用 `IConveyorAllocationStrategy` 分配目标输送线，写入 `line.TargetConveyorId` 与 `TransferTask.TargetCode`，且多行出库能在多输送线间均衡分流。

- [ ] **Step 2: 运行 WMS 测试确认失败**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wms.Tests\WcsDemo.Wms.Tests.csproj`（`BypassSandbox: true`）
Expected: FAIL

- [ ] **Step 3: 实现 `DefaultConveyorAllocationStrategy`、更新出入库/设置服务与 Controllers**

1. 新建 `IConveyorAllocationStrategy.cs` 与 `DefaultConveyorAllocationStrategy.cs`：
   - 读取当前布局的 `DeviceKind.Conveyor` 设备、网格拓扑 `WmsGridGraph`、以及 `ITransferTaskRepository` 中所有 `Queued` / `Executing` / `WaitingPickup` 任务统计每条输送线当前在途负载（入库统计 `SourceCode`，出库统计 `TargetCode`）+ `batchAssignedCounts`。
   - 过滤掉无法连通（同层空车不可达且无提升机跨层连通）的输送线。
   - 按四级键排序：`(同层 ? 0 : 1)` → `总负载` → `距离分`（同层 BFS 距离 / 跨层 `source->hoist + hoist->conveyor`）→ `DeviceId` 字典序，返回最优 `DeviceInstance`。
   - 在 `WmsServiceCollectionExtensions.cs` 注册 `services.AddScoped<IConveyorAllocationStrategy, DefaultConveyorAllocationStrategy>();`。
2. `InboundService.cs`：
   - `CreateAsync` 校验并解析 `sourceConveyorId`（查当前布局 `DeviceKind.Conveyor`）：若传入非空则必须命中；若为空且恰好 1 条输送线则自动绑定，若 0 条抛「当前布局未配置输送线出入口」，若 `>= 2` 条抛「当前布局包含多条输送线，请绑定入库输送线」。落盘至 `InboundOrder.SourceConveyorId`。
   - `ReceiveAsync` 读取 `order.SourceConveyorId`（若历史单据为空回退唯一输送线），解析其 `WmsGridCoord`，将 `sourceConveyorCoord` 传入 `locationService.AllocateForInboundAsync` 与 `reachability.PlanBatchForInboundOrOutboundAsync`，生成的 `TransferTask.SourceCode = conveyor.DeviceId`。
3. `OutboundService.cs`：
   - `StartPickingAsync` 为每条明细按顺序调用 `conveyorAllocationStrategy.AllocateForOutboundAsync(sourceLoc, batchCounts, innerCt)`（批内累计 `batchCounts[conv.DeviceId]++` 实现同单多托自动分流！），调用 `line.AssignConveyor(conveyor.DeviceId)`，将对应的输送线坐标列表传入 `reachability.PlanBatchForInboundOrOutboundAsync(sourceLocations, null, conveyorCoords, innerCt)`，生成的 `TransferTask.TargetCode = conveyor.DeviceId`。
4. `SettingsService.cs` & `SettingsController.cs`：
   - `SimulationSettingDto` / `UpdateSimulationSettingRequest` / `SimulationSettingResponse` 新增 `bool AutoConfirmOutboundPickup = true` 并贯通落库。
5. `InboundOrdersController.cs` & `OutboundOrdersController.cs`：
   - 扩展 `CreateInboundOrderRequest`（新增 `string? SourceConveyorId = null`）、`InboundOrderResponse`（新增 `string? SourceConveyorId`）、`OutboundOrderLineResponse`（新增 `string? TargetConveyorId`）。

- [ ] **Step 4: 运行全量 WMS 测试**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wms.Tests\WcsDemo.Wms.Tests.csproj`（`BypassSandbox: true`）
Expected: PASS（含全部旧测试与新增测试）

- [ ] **Step 5: 提交 Task 6**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wms WcsDemoSolution/src/WcsDemoWebApi/Controllers/InboundOrdersController.cs WcsDemoSolution/src/WcsDemoWebApi/Controllers/OutboundOrdersController.cs WcsDemoSolution/src/WcsDemoWebApi/Controllers/SettingsController.cs WcsDemoSolution/tests/WcsDemo.Wms.Tests
git commit -m "feat(wms,api): add conveyor allocation strategy, inbound conveyor binding, and outbound pickup confirm setting"
```

---

### Task 7: WCS 拓扑、空间预约（精确多桩 + 输送线位锁）与多充电桩并发调度

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Topology/WcsGridTopology.cs:35-314`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/ReservationResourceKey.cs:6-76`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs:310-465`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs:29-145`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs`、`BatteryChargeSchedulerTests.cs`

**Interfaces:**
- Consumes: Task 3 的 `GridCellKind.Conveyor`、多充电桩实体
- Produces:
  - `WcsGridTopology`：
    - `IReadOnlyList<ChargingStation> GetChargingStations(int layer)`
    - `ChargingStation? TryGetChargingStationAt(GridCoord coord)`、`bool IsChargingStation(GridCoord coord)`
    - `bool TryGetConveyorCoord(string deviceId, out GridCoord coord)`、`DeviceInstance? TryGetConveyorAt(GridCoord coord)`
    - `IReadOnlyList<GridCoord> FindStandbyCells(int layer, GridCoord fromCoord)`
  - `ReservationResourceType` 新增 `ConveyorPort`
  - `ReservationResourceKey`：
    - `ChargingStation(GridCoord coord)` → `ToKeyString() => $"ChargingStation({Layer},{Row},{Column})"`
    - `ConveyorPort(string conveyorId)` → `ToKeyString() => $"ConveyorPort({HoistId})"`（复用 `DeviceKey`/`HoistId` 字段存规范化大写设备号）
  - `SpaceReservationManager`：
    - 充电桩按精确坐标 `GridCoord` 预约/释放/查占用：`TryAcquireChargingStation(shuttleId, taskId, GridCoord stationCoord, out conflict)`、`ReleaseChargingStation(shuttleId, GridCoord stationCoord)`、`ReleaseChargingStationsForDevice(shuttleId)`、`IsChargingStationOccupiedByOther(GridCoord stationCoord, string excludeDeviceId)`
    - 输送线独占锁：`TryAcquireConveyorPort(string conveyorId, string ownerDeviceOrKey, long taskId, out string? conflictKey)`、`ReleaseConveyorPort(string conveyorId, long? expectedTaskId = null)`、`IsConveyorPortOccupied(string conveyorId, long? excludeTaskId = null)`、`GetOccupiedConveyorCoords(WcsGridTopology topology, long? excludeTaskId = null)`
  - `BatteryChargeScheduler`：同层多桩时为多台低电量穿梭车按「最近空闲且未在同轮被认领」并发分配不同充电桩

- [ ] **Step 1: 编写多充电桩预约隔离、输送线位独占锁与多桩并发调度单测（先红）**

在 `WcsDemo.Wcs.Tests` 中新增/更新用例：
1. `SpaceReservationManagerTests`：
   - 同层两个不同坐标充电桩 `(1,1,2)` 和 `(1,1,5)` 可分别被 `SHUTTLE-01` 和 `SHUTTLE-02` 同时预约互不冲突；`ToKeyString()` 分别为 `ChargingStation(1,1,2)` 和 `ChargingStation(1,1,5)`。
   - 同一充电桩 `(1,1,2)` 不能被两台车同时预约。
   - `TryAcquireConveyorPort("CONVEYOR-01", "CONVEYOR-01", taskId: 10, out _)` 成功后，同任务重入返回 `true`，不同任务 `taskId: 11` 返回 `false`（`conflictKey == "ConveyorPort(CONVEYOR-01)"`）；`ReleaseConveyorPort("CONVEYOR-01", 10)` 后任务 11 可获取成功。
2. `BatteryChargeSchedulerTests`：
   - 第 1 层有 2 个充电桩 `CHG-L1-R1-C2` 与 `CHG-L1-R1-C6`，两台低电量穿梭车分别位于 `(1,2,2)` 与 `(1,2,6)` → 同一次 `EvaluateShuttles` 分别生成前往最近桩的 2 个 `CreateChargeTaskAction`，不会冲突分配同一桩位。
   - 当其中 1 个桩已被占用时，低电量车自动选择本层另 1 个空闲桩。
   - 充满离桩时 `FindStandbyCells(layer, fromCoord)` 以当前实际充电桩坐标为起点选取待命格。

- [ ] **Step 2: 运行 WCS 测试确认失败**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~Reservation|FullyQualifiedName~BatteryCharge"`（`BypassSandbox: true`）
Expected: FAIL

- [ ] **Step 3: 实现 `WcsGridTopology`、`ReservationResourceKey`、`SpaceReservationManager` 与 `BatteryChargeScheduler`**

1. `WcsGridTopology.cs`：
   - `_chargingStationsByLayer` 改为 `Dictionary<int, List<ChargingStation>>`，新增 `_chargingStationByCoord`（`Dictionary<GridCoord, ChargingStation>`），保留对全部桩位编码的 `_codeToCoord` 映射。
   - 新增 `_conveyorById`（`Dictionary<string, DeviceInstance>`，忽略大小写）与 `_conveyorByCoord`（`Dictionary<GridCoord, DeviceInstance>`），并在 `_codeToCoord` 中也登记 `conveyor.DeviceId -> GridCoord(Layer, Row, Column)`。
   - `FindStandbyCells(int layer, GridCoord? fromCoord = null)`：当提供 `fromCoord` 时按距 `fromCoord` 的曼哈顿距离排序，否则回退本层首个充电桩。
2. `ReservationResourceKey.cs`：
   - 新增 `ReservationResourceType.ConveyorPort`。
   - `ChargingStation(GridCoord coord)` 存入 `(coord.Layer, coord.Row, coord.Column)`，`ToKeyString()` 输出 `ChargingStation({Layer},{Row},{Column})`。
   - 新增 `ConveyorPort(string conveyorId)` → `new(ReservationResourceType.ConveyorPort, 0, 0, 0, conveyorId.ToUpperInvariant())`，`ToKeyString()` 输出 `ConveyorPort({HoistId})`。
3. `SpaceReservationManager.cs`：
   - `TryAcquireChargingStation` / `ReleaseChargingStation` / `IsChargingStationOccupiedByOther` 全部精确比对 `e.Resource.Layer == coord.Layer && e.Resource.Row == coord.Row && e.Resource.Column == coord.Column`。
   - 新增 `ReleaseChargingStationsForDevice(string shuttleId)`（用于离桩或设备断开时按设备释放其持有的任意桩位）。
   - 新增 `TryAcquireConveyorPort` / `ReleaseConveyorPort` / `IsConveyorPortOccupied` / `GetOccupiedConveyorCoords`。
4. `BatteryChargeScheduler.cs`：
   - `EvaluateShuttles` 内部维护 `HashSet<GridCoord> claimedStationsThisTick`（并可传入已有在途 `Charge` 任务的目标桩位集合 `reservedChargeTargetCoords`，避免在任务尚未到达桩前同层另一台低电量车也被派往同一桩！）。
   - `atStation` 改为 `var currentStation = topology.TryGetChargingStationAt(pos); var atStation = currentStation is not null;`。
   - 选桩：遍历 `topology.GetChargingStations(pos.Layer)`，过滤已被占用或被认领的桩位，选距 `pos` 最近（优先曼哈顿/BFS 距离，稳定按 `Code` 排序）的空闲桩位，加入 `claimedStationsThisTick` 并生成 `CreateChargeTaskAction`。
   - 充满离桩调用 `SelectAvailableStandbyCoord(topology, pos, shuttle.DeviceId)`。

- [ ] **Step 4: 运行 WCS 预约与充电调度测试**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~Reservation|FullyQualifiedName~BatteryCharge"`（`BypassSandbox: true`）
Expected: PASS

- [ ] **Step 5: 提交 Task 7**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Topology/WcsGridTopology.cs WcsDemoSolution/src/WcsDemo.Wcs/Routing/ReservationResourceKey.cs WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests
git commit -m "feat(wcs): support per-coordinate multi-charger reservations, conveyor port locks, and nearest-charger scheduling"
```

---

### Task 8: WCS 任务编排与执行引擎重构（解耦输送线与提升机 + 自动/手动搬离确认 + 重启恢复 + WebApi 控制端点）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs:9-144`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs:1-499`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/IWcsEngineControl.cs:1-22`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/IWcsControlService.cs:34-51`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsControlService.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`（输送线阶段、`ShuttleForkStage` 输送线锁获取/释放、`WaitingPickup` 状态分支、`ConfirmConveyorPickupAsync` 事件通道、重启恢复 `WaitingPickup`、多桩在桩判定、`LoadBlockedCargoCellsAsync` 含他任务有货输送线格）
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/WmsTaskCompletionCallback.cs`（验证 `ConfirmPickup` 后 `Status == Completed` 回调正常落账与触发清障恢复）
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/TasksController.cs`（新增 `POST /api/v1/tasks/{id}/confirm-pickup`）
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/DevicesController.cs`（新增 `POST /api/v1/devices/{deviceId}/confirm-pickup`）
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TransferTaskOrchestratorTests.cs`、`WcsEngineEndToEndTests.cs`、`WcsDemoSolution/tests/WcsDemoWebApi.Tests/`

**Interfaces:**
- Consumes: Task 3（`WaitingPickup`、`AutoConfirmOutboundPickup`）、Task 4（模拟器输送线 `IsLoaded` 交接）、Task 7（`ConveyorPort` 锁与拓扑）
- Produces:
  - `ConveyorTransferStage(string ConveyorId, int FromSegment, int ToSegment, GridCoord? VisualCoord, bool IsInbound)`
  - `ShuttleForkStage(string ShuttleId, GridCoord Target, bool IsFetch, bool TargetIsBuffer, string? ConveyorId = null)`
  - `IWcsEngineControl.ConfirmConveyorPickupAsync(long taskId, string? operatorName = null, CancellationToken ct = default)`（返回 `Task<bool>`，启用引擎时走引擎单循环通道）
  - `IWcsControlService.ConfirmTaskPickupAsync(long taskId, string? operatorName = null, CancellationToken ct = default)` 与 `ConfirmConveyorPickupAsync(string deviceId, string? operatorName = null, CancellationToken ct = default)`
  - REST API：`POST /api/v1/tasks/{id}/confirm-pickup` 与 `POST /api/v1/devices/{deviceId}/confirm-pickup`（策略 `OperatorOrAdmin`）

- [ ] **Step 1: 编写编排器解耦与引擎端到端测试（先红）**

1. `TransferTaskOrchestratorTests.cs`：
   - **同层入库（1 层输送线 → 1 层库位）**：生成的阶段序列为 `ConveyorTransfer(IsInbound: true)` → `ShuttleMove(empty -> convCoord)` → `ShuttleFork(Fetch @ convCoord, ConveyorId)` → `ShuttleMove(loaded -> targetCoord)` → `ShuttleFork(Store @ targetCoord)` —— **全程不包含 `LiftMoveStage` 或 `HoistTransferStage`！**
   - **跨层入库（1 层输送线 → 2 层库位）**：`ConveyorTransfer(IsInbound: true)` → 空车到 1 层输送线格 → `Fetch(convCoord)` → `HoistTransferStage(L1 -> L2)` → `ShuttleMove(loaded -> L2 target)` → `Store(targetCoord)` —— **绝不在 2 层井道口取货，而是穿梭车先在 1 层输送线取货再载货乘提升机上 2 层！**
   - **同层出库（1 层库位 → 1 层输送线）**：空车到源库位 → `Fetch` → 载货直达 1 层输送线格 → `Store(convCoord, ConveyorId)` → `ConveyorTransfer(IsInbound: false)` —— **不经过提升机！**
   - **跨层出库（2 层库位 → 1 层输送线）**：空车到 2 层源库位 → `Fetch` → `HoistTransferStage(L2 -> L1)` → 载货到 1 层输送线格 → `Store(convCoord, ConveyorId)` → `ConveyorTransfer(IsInbound: false)` —— **绝不在 2 层井道口放货！**
   - **选车锚点**：入库选车以输送线格 `convCoord` 为锚点，同层在输送线附近的空闲车优先于在目标层的车。
   - **重启恢复**：入库重启时若穿梭车未载货但输送线 `IsLoaded == true`，跳过 `ConveyorTransferStage` 直接派车去 `convCoord` 取货。
2. `WcsEngineEndToEndTests.cs`（真实 TCP + 模拟器全链路）：
   - **入库 E2E**：启动输送线 → 输送线 `IsLoaded` 变 `true` → 穿梭车前往输送线格 `Fetch` → 输送线 `IsLoaded` 变 `false` → 穿梭车上架完成 → 库存落账。
   - **出库自动确认 E2E（默认 `AutoConfirmOutboundPickup = true`）**：穿梭车取货 → 放到输送线格 → 输送线 `IsLoaded` 变 `true` → 启动输送线送出 → `IsLoaded` 变 `false` → 任务自动 `Completed`、输送线预约自动释放、出库单 `Completed`。
   - **出库手动确认 E2E（`AutoConfirmOutboundPickup = false`）**：输送线送出完成后任务进入 `WaitingPickup`，输送线 `ConveyorPort` 预约仍被持有（第二票同输送线任务等待不抢占），但**穿梭车已空闲可接其他任务**；调用 `ConfirmTaskPickupAsync` 后释放 `ConveyorPort`、任务转 `Completed`、库存扣减、出库单 `Completed`。
   - **重启恢复 `WaitingPickup`**：模拟 WCS 重启后自动重占 `WaitingPickup` 任务的 `ConveyorPort` 锁，确认前仍阻塞新任务占用该输送线。

- [ ] **Step 2: 运行 WCS 测试确认失败**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj`（`BypassSandbox: true`）
Expected: FAIL

- [ ] **Step 3: 重构 `TransferTaskOrchestrator`、`WcsEngine` 与 WebApi 确认端点**

1. `ExecutionStage.cs`：
   - `ConveyorTransferStage` 增加 `bool IsInbound = true`。
   - `ShuttleForkStage` 增加 `string? ConveyorId = null`。
   - `TaskExecutionContext` 增加 `public string? HeldConveyorId { get; set; }`（追踪当前任务是否持有 `ConveyorPort` 锁，确保失败/取消/完成时绝不泄漏锁！）。
2. `TransferTaskOrchestrator.cs`：
   - `TryResolveTaskOriginCoord`：入库任务优先 `topology.TryGetConveyorCoord(task.SourceCode, out anchor)`（直接锚定输送线坐标！）。
   - 重写 `BuildInboundStages`：
     - 解析 `convCoord`（`topology.TryGetConveyorCoord(conveyorId, out var convCoord)`）与 `targetCoord`。
     - 阶段序列：`ConveyorTransferStage(conveyorId, InboundFrom, InboundTo, convCoord, IsInbound: true)` → `BuildShuttleReachStages(shuttleCoord -> convCoord, isLoaded: false)` → `ShuttleForkStage(shuttleId, convCoord, IsFetch: true, TargetIsBuffer: false, ConveyorId: conveyorId)` → `BuildShuttleReachStages(convCoord -> targetCoord, isLoaded: true)` → `ShuttleForkStage(shuttleId, targetCoord, IsFetch: false, TargetIsBuffer: false)`。
   - 重写 `BuildOutboundStages`：
     - 解析 `sourceCoord` 与 `convCoord`（`topology.TryGetConveyorCoord(conveyorId, out var convCoord)`）。
     - 阶段序列：`BuildShuttleReachStages(shuttleCoord -> sourceCoord, isLoaded: false)` → `ShuttleForkStage(shuttleId, sourceCoord, IsFetch: true, TargetIsBuffer: false)` → `BuildShuttleReachStages(sourceCoord -> convCoord, isLoaded: true)` → `ShuttleForkStage(shuttleId, convCoord, IsFetch: false, TargetIsBuffer: false, ConveyorId: conveyorId)` → `ConveyorTransferStage(conveyorId, OutboundFrom, OutboundTo, convCoord, IsInbound: false)`。
   - 重写 `BuildStagesForRecovery`：
     - 入库：车已载货 → 直奔 `targetCoord` 放货；车未载货但 `_stateStore.TryGet(conveyorId)?.IsLoaded == true` → 跳过 `ConveyorTransferStage`，直接从当前位置去 `convCoord` `Fetch` 再去 `targetCoord` `Store`；否则完整 `BuildInboundStages`。
     - 出库：车已载货 → 直奔 `convCoord` `Store` + `ConveyorTransferStage(out)`；车未载货且 `_stateStore.TryGet(conveyorId)?.IsLoaded == true` 且存在已完成的 `Store` 历史步骤 → 直接执行 `ConveyorTransferStage(out)`；否则完整 `BuildOutboundStages`。
3. `WcsEngine.cs`：
   - **输送线独占锁生命周期**：
     - `ConveyorTransferStage`（`IsInbound == true`）：下发前调用 `_reservations.TryAcquireConveyorPort(conveyor.ConveyorId, conveyor.ConveyorId, ctx.TaskId, out var conflict)`；若已被占则 `RecordWaitingAsync` 等待，不发指令；获取成功设 `ctx.HeldConveyorId = conveyor.ConveyorId`；同时向 `DispatchStepAsync` 传入 `resourceKey: ReservationResourceKey.ConveyorPort(conveyor.ConveyorId).ToKeyString()`、`fromCoord: conveyor.VisualCoord`、`toCoord: conveyor.VisualCoord`。
     - `ShuttleForkStage`（`!IsFetch && ConveyorId is not null`，出库放货至输送线）：下发前调用 `_reservations.TryAcquireConveyorPort(fork.ConveyorId, fork.ConveyorId, ctx.TaskId, out var conflict)`（若输送线当前 `IsLoaded` 或被他任务锁住则等待！）；获取成功设 `ctx.HeldConveyorId = fork.ConveyorId`。
     - `ShuttleForkStage`（`IsFetch && ConveyorId is not null`，入库车从输送线取走货）：`TaskCompleted` 回调成功后，立刻调用 `_reservations.ReleaseConveyorPort(fork.ConveyorId, ctx.TaskId)` 并清空 `ctx.HeldConveyorId = null`！
   - **出库搬离确认分支（`CompleteActiveTaskAsync` 前置判定）**：
     - 当 `ctx.TaskType == TransferTaskType.Outbound` 且最后阶段 `ConveyorTransferStage` 完成：读取当前 `SimulationSetting.AutoConfirmOutboundPickup`（可随热重载/定期缓存并在 `UpdateSimulationSettingAsync` 后同步刷新，或直接单次作用域查库确保实时生效！）。
     - 若 `AutoConfirmOutboundPickup == true`：释放 `ctx.HeldConveyorId`（`ReleaseConveyorPort`），照常执行 `CompleteActiveTaskAsync`（`Completed` + 回调 + SignalR）。
     - 若 `AutoConfirmOutboundPickup == false`：调用 `TransitionTaskToWaitingPickupAsync(ctx, ct)`：
       1. 从 `_activeTasks` 移除 `ctx.TaskId`（**立即释放穿梭车空闲！**）；
       2. **保留** `_reservations` 中的 `ConveyorPort(conveyorId)` 预约；
       3. DB 中调用 `task.MarkWaitingPickup()`，写入 `TaskEvent(TaskEventType.WaitingPickup, ...)`；
       4. 推送 SignalR `TaskProgressEvent(..., TransferTaskStatus.WaitingPickup, ...)` 与 `TaskWaitingEvent(ctx.TaskId, ctx.TaskNo, conveyorId, $"ConveyorPort({conveyorId})", 0, ...)`。
   - **人工确认搬离处理**：
     - 新增内部通道事件 `ConfirmPickupChannelEvent(long TaskId, string? OperatorName, TaskCompletionSource<bool> Completion)`。
     - `WcsEngine` 单循环消费该事件：查库校验任务为 `WaitingPickup` → 调用 `task.ConfirmPickup()` + 保存 + 写 `OperationLog` → 释放 `_reservations.ReleaseConveyorPort(task.TargetCode, task.Id)` → 调用 `ITaskCompletionCallback.OnTaskCompletedAsync(task.Id, ct)` → 推送 `TaskCompleted` → 立即触发一次 `DispatchQueuedTasksAsync` 让等待该输送线的后续任务马上启动！
   - **失败与重启恢复**：
     - `FailStepAndTaskAsync` 中若 `ctx.HeldConveyorId is not null` 且输送线未载货（`!(_stateStore.TryGet(ctx.HeldConveyorId)?.IsLoaded ?? false)`），释放 `ConveyorPort` 锁避免死锁；若输送线确实有货则由重发恢复流程接管。
     - `RecoverExecutingTasksIfReadyAsync` 启动时同步查询 `taskRepo.ListWaitingPickupAsync(ct)`，对每个 `WaitingPickup` 任务调用 `_reservations.TryAcquireConveyorPort(t.TargetCode, t.TargetCode, t.Id, out _)` 恢复锁定。
   - **多充电桩同步**：
     - `HandleStatusReportedAsync`：使用 `topology.IsChargingStation(coord)` 判定在桩；离桩时调用 `_reservations.ReleaseChargingStationsForDevice(runtime.DeviceId)`；`DispatchQueuedTasksAsync` 中 `LeaveCharger` 启动时同样调用 `ReleaseChargingStationsForDevice(shuttleId)`。
   - **载货障碍排除**：
     - `LoadBlockedCargoCellsAsync`：追加 `_reservations.GetOccupiedConveyorCoords(topology, excludeTaskId)` 与实报 `IsLoaded == true` 的其他输送线格，防止他任务的载货穿梭车碾压有货输送线格。
4. `WcsControlService.cs`、`TasksController.cs`、`DevicesController.cs`：
   - 新增 `POST /api/v1/tasks/{id}/confirm-pickup` 与 `POST /api/v1/devices/{deviceId}/confirm-pickup`（查找该输送线当前 `WaitingPickup` 的出库任务并确认搬离；若无待确认任务返回 400 `DomainException`）。
   - `WcsControlService` 优先走 `IWcsEngineControl.ConfirmConveyorPickupAsync`；若引擎处于禁用态（WebApi 独立测试），在事务中直接执行 `task.ConfirmPickup()` + `ITaskCompletionCallback.OnTaskCompletedAsync` + 审计日志。

- [ ] **Step 4: 运行阶段 9.3 全量后端编译与测试（里程碑 3）**

Run: `dotnet build WcsDemoSolution\WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1`
Run: `dotnet test WcsDemoSolution\WcsDemoSolution.slnx --filter "Category!=MySqlIntegration"`（`BypassSandbox: true`）
Expected: 编译 0 警告 0 错误，全量离线后端单测 + 集成测试全绿

- [ ] **Step 5: 提交 Task 8**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs WcsDemoSolution/src/WcsDemo.Wms/Services/WmsTaskCompletionCallback.cs WcsDemoSolution/src/WcsDemoWebApi WcsDemoSolution/tests/WcsDemo.Wcs.Tests WcsDemoSolution/tests/WcsDemoWebApi.Tests
git commit -m "feat(wcs,api): decouple conveyor ports from lifts and support auto/manual outbound pickup confirmation"
```

---

## 阶段 9.4：前端建模器、业务页面、监控大屏适配与文档收尾（问题 3 + 问题 1 前端闭环）

### Task 9: 前端仓库建模器适配（输送线边界特殊格 + 单层多充电桩）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/layout.ts:1-92`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/types.ts:67-106`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue:85-100`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue:18-34`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/DevicePalette.vue:11-30`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/PropertyInspector.vue:13-392`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts:41-525`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutValidator.ts:122-443`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutTemplates.ts:55-290`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutValidator.spec.ts`、`layoutTemplates.spec.ts`、`WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/layout.spec.ts`

**Interfaces:**
- Consumes: Task 3 & Task 5 后端布局模型（`GridCellKind.Conveyor`、第 1 层边界校验、单层多充电桩）
- Produces:
  - `GridCellKind = 'Location' | 'Aisle' | 'ChargingStation' | 'Buffer' | 'HoistAccess' | 'Conveyor'`
  - `EditorTool` 新增 `'paint-conveyor'`（非第 1 层禁用并提示仅第 1 层可放输送线）
  - `CELL_KIND_META.Conveyor`（`label: '输送线'`, `shortLabel: '线'`, 青绿配色 `#ccfbf1` 填充 / `#0f766e` 边框）
  - 建模器设备-特殊格双向联动：拖入/快速添加/移动/删除 `Conveyor` 设备强制锁定在 `layer = 1` 并自动同步对应边界格为 `Conveyor` / 复原为 `Aisle`（与 `Lift`/`HoistAccess` 体验完全一致）
  - 充电桩自动编码改为 `CHG-L${layer}-R${row}-C${column}`，`resizeLayoutDraft` 不再降级同层第 2+ 个充电桩

- [ ] **Step 1: 编写前端建模校验、模板与 Store 单测（先红）**

在 `layoutValidator.spec.ts`、`layoutTemplates.spec.ts`、`layout.spec.ts` 新增测试用例：
1. `layoutValidator.spec.ts`：
   - 同层放置 2 个不同坐标充电桩（`CHG-L1-R1-C2`、`CHG-L1-R1-C4`）返回 `issues.length === 0`；同层 0 个充电桩仍报 `CHARGING_STATION_COUNT`。
   - 输送线格或 `Conveyor` 设备放在内部非边界位置（如 3×4 的 `R2-C2`）报 `CONVEYOR_NOT_ON_BOUNDARY`；放在第 2 层（`layer = 2`）报 `CONVEYOR_LAYER_INVALID`（「输送线只能放置在第一层」）。
   - `Conveyor` 设备与 `Conveyor` 格未一一对应报 `CONVEYOR_MISSING_CELL` / `CONVEYOR_CELL_ORPHAN`。
   - 默认模板 `createStarterLayout` 将 `CONVEYOR-01` 放在第 1 层独立边界格且与 `LIFT-01` 不重叠，校验 0 错误。
2. `layoutTemplates.spec.ts`：
   - `resizeLayoutDraft` 保留同一层原有的 2 个充电桩不降级为 `Aisle`，且编码互不重复。
3. `stores/__tests__/layout.spec.ts`：
   - 在第 1 层连续绘制 2 个 `ChargingStation`，自动生成互异编码且 `validationIssues` 为空。
   - 在第 1 层添加/移动/删除 `Conveyor` 设备自动联动设置/复原 `Conveyor` 格；在第 2 层调用 `addDevice('Conveyor', ...)` 自动落在第 1 层边界格（或 `paintCell` 拒绝在第 2 层绘制 `Conveyor`）。

- [ ] **Step 2: 运行前端建模器相关单测确认失败**

Run: `Set-Location WcsDemoSolution\src\WcsDemo.Web; npm test -- src/utils/__tests__/layoutValidator.spec.ts src/utils/__tests__/layoutTemplates.spec.ts src/stores/__tests__/layout.spec.ts`
Expected: FAIL

- [ ] **Step 3: 实现建模器输送线特殊格（仅第 1 层边界）与单层多充电桩支持**

1. `src/types/layout.ts`：`GridCellKind` 新增 `'Conveyor'`。
2. `src/components/warehouse-canvas/types.ts`：`CELL_KIND_META` 新增 `Conveyor` 配色与图例。
3. `src/stores/layout.ts`：
   - `EditorTool` 增加 `'paint-conveyor'`；切换楼层至非第 1 层时若当前工具为 `'paint-conveyor'` 自动切回 `'select'`。
   - `paintCell`：当 `kind === 'Conveyor' && activeLayer.value !== 1` 时拒绝绘制（不污染高楼层）。
   - `syncSpecialMetadata`：新增充电桩默认编码改为 `` `CHG-L${c.layer}-R${c.row}-C${c.column}` ``。
   - 参照 `setLiftShaftCells` / `syncLiftShaftOnMove` 实现 `setConveyorCell(row, column, kind)` 与 `syncConveyorCellOnMove`，在 `addDevice` / `moveDevice` / `updateDevice` / `removeDevice` 中对 `Conveyor` 强制固定 `layer = 1` 并自动维护 `Conveyor` 设备与第 1 层 `GridCellKind = 'Conveyor'` 格的双向绑定（移出或删除后若旧格无其他设备则复原为 `Aisle`；落位在非边界坐标时由实时校验标红提示「输送线只能放在第 1 层边界位置」）。
4. `src/components/modeler/ModelerToolbar.vue`、`DevicePalette.vue`、`WarehouseCanvas.vue`、`PropertyInspector.vue`：
   - 工具栏加入 `paint-conveyor`（「输送线格」），当 `activeLayer !== 1` 时禁用该按钮并提示「仅第 1 层可放置输送线」。
   - `DevicePalette.vue`：文案注明「仅第 1 层边界 · 出入库出入口」；在非第 1 层快速添加或拖入 `Conveyor` 时提示并自动切到第 1 层完成放置。
   - `WarehouseCanvas.vue` `paintToolKind` 映射 `'paint-conveyor' -> 'Conveyor'`。
   - `PropertyInspector.vue`：`cellKindOptions` 增加 `{ value: 'Conveyor', label: '输送线（仅1层边界）', disabled: layer !== 1 }`；选中 `Conveyor` 设备时楼层栏位固定展示「第 1 层（固定）」禁止修改至其他层。
5. `src/utils/layoutValidator.ts`：
   - `validateStationsAndBuffers`：`stationCount !== 1` 改为 `stationCount < 1`（提示 `第 ${layer} 层至少需要 1 个充电桩，当前 0 个`）；`SPECIAL_CELL_DISCONNECTED` 覆盖 `'Conveyor'`；对 `cell.kind === 'Conveyor' && cell.layer !== 1` 报 `CONVEYOR_LAYER_INVALID`（`输送线只能放置在第一层，当前位于第 ${cell.layer} 层`）。
   - `validateDevicesAndHoists`：新增输送线楼层校验（`dev.layer !== 1` → `CONVEYOR_LAYER_INVALID`）、边界校验（`row === 1 || row === rows || column === 1 || column === columns` → `CONVEYOR_NOT_ON_BOUNDARY`）、`Conveyor` 设备坐标唯一性校验（`CONVEYOR_COORD_DUPLICATE`）、与 `Conveyor` 格双向一对一校验（`CONVEYOR_MISSING_CELL` / `CONVEYOR_CELL_ORPHAN`）。
   - `validateReachability`：当存在 `Conveyor` 时，从第 1 层所有输送线格出发做跨层 BFS（经 `HoistAccess` 跨层跳转）校验所有 `Location` 可达；无 `Conveyor` 时保留原 `HoistAccess` 校验。
6. `src/utils/layoutTemplates.ts`：
   - `createStarterLayout`：将 `CONVEYOR-01` 移至第 1 层边界独立格 `(layer: 1, row: rows, column: 1)`（确保不与 `LIFT-01 (1, 1)`、`ChargingStation`、`Buffer` 冲突）并将该格 `kind` 设为 `'Conveyor'`。
   - `resizeLayoutDraft`：删除 `else if (stations.length > 1)` 降级为 `Aisle` 的代码块；新生成默认充电桩编码改为 `` `CHG-L${c.layer}-R${c.row}-C${c.column}` ``；若缩放导致第 1 层输送线落入内部，自动钳位至第 1 层最近边界并同步其 `Conveyor` 格。

- [ ] **Step 4: 运行建模器前端单测与类型检查**

Run: `Set-Location WcsDemoSolution\src\WcsDemo.Web; npm test -- src/utils/__tests__/ src/stores/__tests__/ src/components/modeler/; if ($LASTEXITCODE -eq 0) { npm run typecheck }`
Expected: PASS

- [ ] **Step 5: 提交 Task 9**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/types/layout.ts WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/types.ts WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue WcsDemoSolution/src/WcsDemo.Web/src/components/modeler WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutValidator.ts WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutTemplates.ts WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__ WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__
git commit -m "feat(web): support boundary conveyor cells and multi-charger layers in warehouse modeler"
```

---

### Task 10: 前端出入库页面、监控大屏、设备管理、设置开关适配与全项目收尾同步

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts:75-125`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/wcs.ts:1-140`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/api/orders.ts`、`tasks.ts`、`devices.ts`、`settings.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/utils/formatters.ts:20-120`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/types.ts`、`renderer.ts:515-575`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/SimulationSettingsDialog.vue:1-200`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/InboundOrdersView.vue:1-360`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/OutboundOrdersView.vue:1-350`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue:115-530`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/TasksView.vue`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/DevicesView.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/formatters.spec.ts`、`src/components/devices/__tests__/SettingsDialogs.spec.ts`、`src/api/__tests__/wcsAndSystemApis.spec.ts`、`src/views/__tests__/InboundOrdersView.spec.ts`、`src/views/__tests__/OutboundOrdersView.spec.ts`、`LiveMonitorView.spec.ts`
- Docs（合并收尾时同步更新）: `WcsDemoSolution/docs/progress.md`、`CLAUDE.md`、`WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`

**Interfaces:**
- Consumes: Task 6 & Task 8 全部后端新字段与 API（`sourceConveyorId`、`targetConveyorId`、`autoConfirmOutboundPickup`、`WaitingPickup`、`POST /v1/tasks/{id}/confirm-pickup`、`POST /v1/devices/{deviceId}/confirm-pickup`、`ChargingStation(layer,row,col)`、`ConveyorPort(deviceId)`）
- Produces:
  - 完整的入库绑定输送线 UI、出库自动分配输送线**醒目展示与接货引导** UI（列表高亮列 + 开始拣货强提示通知 + 详情顶栏高亮横幅 + 坐标标注）、仿真设置自动/手动确认搬离开关、输送线载货/待搬离画布可视化与一键确认搬离交互、多充电桩精确预约高亮

- [ ] **Step 1: 编写前端格式化器、设置弹窗、出入库表单与监控大屏单测（先红）**

1. `formatters.spec.ts`：
   - `parseReservationResourceKey('ChargingStation(2,1,4)')` → `{ type: 'ChargingStation', layer: 2, row: 1, column: 4 }`；同时兼容旧格式 `'ChargingStation(2)'`。
   - `parseReservationResourceKey('ConveyorPort(CONVEYOR-01)')` → `{ type: 'ConveyorPort', deviceId: 'CONVEYOR-01' }`。
   - `WaitingPickup` 任务状态中文标签返回 `'待确认搬离'`。
2. `SettingsDialogs.spec.ts` & `wcsAndSystemApis.spec.ts`：
   - `SimulationSettingsDialog` 渲染「输送线出库自动确认搬离」开关，默认 `true`，切换为 `false` 后提交 `updateSimulationSettingApi` 携带 `autoConfirmOutboundPickup: false`。
3. `InboundOrdersView.spec.ts`：
   - 打开新建入库单弹窗，展示当前布局的输送线选项（当只有 1 条时自动默认选中），提交 `createInboundOrderApi` 时携带 `sourceConveyorId`。
4. `OutboundOrdersView.spec.ts`：
   - 出库单列表独立渲染醒目「出库输送线」标签（含输送线编号与所在楼层/坐标，如 `CONVEYOR-01 (L1-R3-C1)`）。
   - 点击「开始拣货」后展示包含分配输送线编号与坐标的醒目通知；打开详情抽屉顶部渲染高亮接货引导横幅（并在关联任务处于 `WaitingPickup` 时展示「确认已搬离」按钮）。
5. `LiveMonitorView.spec.ts`：
   - 同层 2 个充电桩时，预约键 `ChargingStation(1,1,4)` 仅高亮 `(1, 4)` 格，不误亮 `(1, 2)` 格。
   - 存在 `WaitingPickup` 出库任务时，在监控大屏侧边栏置顶渲染醒目待搬离引导卡片（含输送线编号、坐标、出库单号与「确认已搬离」按钮），点击调用 `confirmDevicePickupApi` / `confirmTaskPickupApi`。

- [ ] **Step 2: 运行对应前端测试确认失败**

Run: `Set-Location WcsDemoSolution\src\WcsDemo.Web; npm test -- src/utils/__tests__/formatters.spec.ts src/components/devices/__tests__/SettingsDialogs.spec.ts src/views/__tests__/OutboundOrdersView.spec.ts src/views/__tests__/LiveMonitorView.spec.ts`
Expected: FAIL

- [ ] **Step 3: 实现前端类型、API、画布输送线载货渲染与业务视图**

1. **类型与 API**：
   - `types/wms.ts`：`CreateInboundOrderRequest` 新增 `sourceConveyorId?: string`；`InboundOrderDto` 新增 `sourceConveyorId: string | null`；`OutboundOrderLineDto` 新增 `targetConveyorId: string | null`。
   - `types/wcs.ts`：`TransferTaskStatus` 新增 `'WaitingPickup'`；`TaskEventType` 新增 `'WaitingPickup'`；`SimulationSettingDto` 新增 `autoConfirmOutboundPickup: boolean`。
   - `api/tasks.ts`：新增 `confirmTaskPickupApi(taskId: number)`（`POST /v1/tasks/${taskId}/confirm-pickup`）。
   - `api/devices.ts`：新增 `confirmDevicePickupApi(deviceId: string)`（`POST /v1/devices/${encodeURIComponent(deviceId)}/confirm-pickup`）。
2. **格式化器与画布渲染**：
   - `utils/formatters.ts`：`ParsedReservationResource` 扩展 `{ type: 'ChargingStation'; layer: number; row?: number; column?: number }` 与 `{ type: 'ConveyorPort'; deviceId: string }`，支持新旧充电桩键与输送线位键；补全 `WaitingPickup` 状态标签与 `warning` 徽标色。
   - `components/warehouse-canvas/types.ts` & `renderer.ts`：`CanvasLiveDevice` 增加可选 `waitingPickup?: boolean`；在 `renderer.ts` 绘制 `Conveyor` 设备节点时：
     - 当 `dev.isLoaded === true` 时，在输送线矩形上方叠加醒目的琥珀色货物方块（与穿梭车载货视觉语言统一），直观呈现「输送线格上有货 / 动作完成后货物消失」！
     - 当 `dev.waitingPickup === true` 时，叠加醒目橙色高亮外框与「待搬离」角标，便于大屏一眼定位待人工取货的输送线口。
3. **入库单页（`InboundOrdersView.vue`）**：
   - `loadAll` 同步拉取 `getCurrentLayoutApi()` 提取 `devices.filter(d => d.kind === 'Conveyor')` 作为可选入库输送线列表。
   - 新建入库单弹窗新增必选下拉框「入库输送线」（展示 `${d.deviceId} (L${d.layer}-R${d.row}-C${d.column})`），打开弹窗时若列表非空自动默认选中第 1 条（1 条时无需多余操作，多条时可自由切换）。
   - 表格与详情抽屉展示 `sourceConveyorId`（含楼层与坐标）。
4. **出库单页（`OutboundOrdersView.vue` — 醒目接货引导）**：
   - `loadAll` 同步拉取 `getCurrentLayoutApi()` 建立输送线 `deviceId -> { layer, row, column }` 坐标映射，同时按需拉取关联 `WaitingPickup` 任务状态。
   - **主表独立醒目列「出库输送线（接货口）」**：对已分配输送线的出库单（特别是 `Picking` / `Completed` 状态），使用高对比度实心标签 `<el-tag type="warning" effect="dark">`（拣货中）或 `<el-tag type="success" effect="dark">`（已完成）加粗展示每个去重输送线编号及精确坐标（如 **`CONVEYOR-01 · 1层 R3-C1`**），让人在列表一眼看清去哪个口等待搬运。
   - **「开始拣货」即时强提醒**：`handlePick` 成功后使用 `ElNotification({ type: 'success', title: '已分配出库输送线', duration: 8000, message: ... })` 醒目播报本次出库单号与自动分配的全部输送线编号及所在层/坐标（如「请前往 **CONVEYOR-01 (1层 R3-C1)** 等待接货」）。
   - **详情抽屉顶部高亮接货横幅 + 明细高亮列**：
     - 详情抽屉顶部使用醒目 `<el-alert type="warning" :closable="false" show-icon>`（或自定义高对比接货卡片）大字展示「出库接货口：`CONVEYOR-01 (1层 R3-C1)`」，方便操作员对照核验；
     - 若该出库单存在 `WaitingPickup` 关联任务，横幅右侧直接提供醒目的「确认已搬离（释放输送线）」按钮（`Operator` 及以上权限），无需切页即可完成确认；
     - 详情明细表中「出库输送线」列同样以高对比度 Tag 展示 `line.targetConveyorId` 及其层/坐标。
5. **仿真与调度参数弹窗（`SimulationSettingsDialog.vue`）**：
   - 新增「输送线出库搬离确认」分区或控件：`<el-switch v-model="form.autoConfirmOutboundPickup" active-text="自动确认（默认）" inactive-text="手动确认" />` 并配简明提示「开启后，出库输送线动作完成即自动确认货物已搬走并释放输送线位；关闭后需在监控大屏/出库单/任务中心/设备页人工确认搬离」。
6. **实时监控大屏（`LiveMonitorView.vue`）、任务中心（`TasksView.vue`）与设备管理（`DevicesView.vue`）**：
   - `LiveMonitorView.vue`：
     - `currentLayerReservations`：对 `ChargingStation` 预约优先按 `(parsed.row, parsed.column)` 精确定位（旧格式回退按层查找）；对 `ConveyorPort` 预约查找对应输送线设备坐标，若在当前层则叠加预约高亮框！
     - 拉取并追踪处于 `WaitingPickup` 的出库任务列表（订阅 `TaskProgress`/`TaskCompleted`/`TaskWaiting` 自动刷新），将 `waitingPickup: true` 映射到对应输送线的 `CanvasLiveDevice`。
     - 顶部工具栏在存在待确认搬离任务时显示醒目橙色标签；右侧边栏**置顶渲染醒目的「出库待搬离提醒」卡片**（列明每条待搬离的输送线编号、楼层坐标、关联出库单号及「确认已搬离」按钮），并在选中输送线详情与实时设备列表同样提供「确认已搬离」按钮（`isOperatorOrAbove` 权限控制）。
   - `TasksView.vue`：筛选与列表支持 `WaitingPickup` 状态，出库任务的目标列以醒目 Tag 标识输送线编号，行操作对 `WaitingPickup` 任务展示「确认搬离」按钮（调用 `confirmTaskPickupApi(task.id)`）。
   - `DevicesView.vue`：输送线设备卡片支持显示载货态与待确认搬离态，并在待确认时提供「确认搬离」按钮。

- [ ] **Step 4: 运行全栈最终回归验证（里程碑 4）**

后端全量编译与离线测试：
```powershell
dotnet build WcsDemoSolution\WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
dotnet test WcsDemoSolution\WcsDemoSolution.slnx --filter "Category!=MySqlIntegration"
```
前端全量检查、单测与生产构建：
```powershell
Set-Location WcsDemoSolution\src\WcsDemo.Web
npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm test }; if ($LASTEXITCODE -eq 0) { npm run build }
```
Expected: 后端 0 警告 0 错误、全部离线单测与集成测试全绿；前端 `typecheck / lint / test / build` 全部 0 错误全绿。

- [ ] **Step 5: 提交 Task 10 并在合并前同步文档**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web
git commit -m "feat(web): adapt inbound/outbound views, pickup confirmation switch, live monitor conveyor cargo, and multi-charger overlays"
```
合并至 `main` 后，同步更新 `WcsDemoSolution/docs/progress.md`、`CLAUDE.md` 与 `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md` 中的阶段 9 交付记录与关键裁决。

---

## Self-Review Checklist

1. **需求覆盖度检查**：
   - **问题 1（输送线为仅限第 1 层边界的出入口特殊格，与提升机解耦；入库绑定输送线入口，启动输送线落货后穿梭车取货；出库自动分配输送线并醒目展示接货口，穿梭车放货后输送线送出货物消失；手动/自动确认搬离开关且默认自动）**：完整覆盖于 Task 3（领域模型与迁移）、Task 4（模拟器第 1 层与边界校验及 `IsLoaded` 交接）、Task 5（WMS 第 1 层与边界校验及输送线锚点可达性）、Task 6（`IConveyorAllocationStrategy` 自动分配、入库绑定、设置开关）、Task 8（WCS 编排彻底解耦提升机、`ConveyorPort` 独占锁、`WaitingPickup` 手动/自动分支与重启恢复）、Task 9–10（前端建模器第 1 层约束与校验、入库绑定、出库醒目接货口展示与强提示通知、设置开关、监控大屏/任务/设备确认搬离与载货渲染）。
   - **问题 2（画布与仓库地图支持拖拽平移，放大后可浏览全局）**：完整覆盖于 Task 1（锚点缩放纯函数 + 监控设备事件解耦）与 Task 2（左键拖拽平移 + 点击阈值 + `pan` 抓手工具 + `Space + 拖拽` + window 捕获 + O(1) `setViewport` 渲染）。
   - **问题 3（单层允许放置多个充电桩）**：完整覆盖于 Task 3（删除 DB `(LayoutVersionId, Layer)` 唯一索引改为坐标唯一索引）、Task 4（模拟器校验放宽为 `>= 1`）、Task 5（WMS 校验放宽 + 坐标默认编码 `CHG-L{layer}-R{row}-C{col}`）、Task 7（`WcsGridTopology` 多桩集合、`ChargingStation(layer,row,col)` 精确预约、`BatteryChargeScheduler` 最近空闲桩防同轮撞车调度）、Task 9–10（建模器保留多桩不降级、监控大屏精确坐标预约高亮）。
2. **可扩展性与可维护性检查**：
   - 出库输送线分配抽象为 `IConveyorAllocationStrategy`（与既有 `ILocationAllocationStrategy` 对称），未来增加「单向入口/单向出口」「按 SKU/区域绑定出口」无需改动 `OutboundService`。
   - 输送线物理状态复用了既有 `DeviceStatus.IsLoaded`（零 TCP 协议破坏性变更），与真实 PLC 光电到位传感器信号完全同构。
   - 手动确认搬离走 `WcsEngine` 统一 `Channel` 单循环，释放穿梭车但保留 `ConveyorPort` 预约并落库 `WaitingPickup`，兼顾并发安全、穿梭车利用率与重启容灾。
3. **类型与签名一致性检查**：
   - `GridCellKind.Conveyor`（Domain）↔ `GridCellType.Conveyor`（Simulator）↔ `'Conveyor'`（Web）三端枚举字符串完全一致。
   - 预约键格式 `ChargingStation({Layer},{Row},{Column})` 与 `ConveyorPort({DeviceId})` 前后端（`ReservationResourceKey.cs` ↔ `formatters.ts` ↔ `LiveMonitorView.vue`）完全一致。
   - API 字段名 `sourceConveyorId`、`targetConveyorId`、`autoConfirmOutboundPickup` 与状态名 `WaitingPickup` 前后端完全一致。
4. **无占位符扫描**：全部 10 个 Task 均包含明确文件路径、接口契约（Consumes/Produces）、具体测试用例与验证命令，无 `TBD`/`TODO` 占位符。
