# 阶段 10：人工介入恢复、提升机防坠机与三类任务异步节拍、冲突改道根治与建模器导入导出实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 一次性彻底解决实测暴露的四项关键问题：（1）**仓库建模器 JSON 导入导出**，解决新部署环境只能手工重建仓库的问题（导出全角色可用，导入仅 `Admin`）；（2）**根治穿梭车冲突重找路径失效与重启才恢复的 7 处内存预约/计时器缺陷**（等待不放未用窗口、幽灵物理格永久泄漏、换键重置 60s 计时、故障恢复自锁、跨层申请失败漏锁与固定提升机不重选、相邻充电桩切桩漏锁等）；（3）**重构穿梭车进出提升机防坠机逻辑、三类提升机任务异步节拍与同层寻路排除提升机格**（穿梭车在井道外侧格等候且与提升机 `EmptyMove` 空箱升降异步并行，WCS 实现 `EmptyMove` / `CarryShuttle` / 预留 `CarryCargo` 三类任务前置条件校验，平时同层寻路与布局可达性均禁止借道 `HoistAccess`）；（4）**人工介入恢复能力**（设备管理页为穿梭车/提升机/输送线提供「恢复默认」按钮；监控大屏支持编辑选中库位的信息/状态与选中输送线的站台状态，全部修改权限严格限定为 `Admin` 与 `Operator`）。

**Architecture:** 严格遵循模块化单体与内向依赖规范（`Domain` / `Contracts` 零依赖；`Wms` / `Infrastructure` 依赖 `Domain`；`Wcs` 依赖 `Domain + Contracts`；`DeviceSimulator` 依赖 `Contracts`；`Web` 复用 `WarehouseCanvas.vue`）。整个计划无需新增 EF Core 数据库表结构迁移（`InventoryTransactionType` 存 `varchar(32)`，`TaskStep` 索引非唯一，天然支持并发双设备步骤）。按依赖层次与风险由低到高拆分为 **4 个可独立验收子阶段（10.1 建模器导入导出 → 10.2 冲突改道与预约根治 → 10.3 提升机防坠机与异步节拍 → 10.4 人工介入恢复与收尾）共 10 个 Task**。

**Tech Stack:** .NET 10 / ASP.NET Core Web API / EF Core 9.0.23 + Pomelo 9.0.0（MySQL 8）/ SignalR / xUnit；Vue 3 + TypeScript + Vite 5.4 + Element Plus + Pinia + Konva.js + Vitest 2.1。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（阶段 10 需求以用户 2026年12月02日 实测反馈与本计划为准，合并收尾时同步更新设计文档、`progress.md` 与 `CLAUDE.md`）。

## Global Constraints

- **依赖方向不可破坏**：`WcsDemo.Domain` 与 `WcsDemo.Contracts` 零外部项目依赖；`WcsDemo.Wms` 不引用 `WcsDemo.Wcs` 或 `WcsDemo.Infrastructure`；`WcsDemo.DeviceSimulator` 仅引用 `WcsDemo.Contracts`。
- **零数据库迁移**：不修改表结构或唯一索引；`InventoryTransactionType.ManualAdjust` 直接沿用既有 `varchar(32)` 字符串枚举映射；`TaskStep` 并发步骤沿用既有单调 `NextSegmentIndex++` 与非唯一 `(TransferTaskId, SegmentIndex)` 索引。
- **枚举序列化与权限策略**：API 与 TCP 协议 JSON 统一 `JsonStringEnumConverter(allowIntegerValues: false)`（PascalCase 字符串，拒绝整数）；问题 1 全部新增写接口统一使用 `[Authorize(Policy = AuthPolicies.OperatorOrAbove)]`（仅允许 `Admin` 和 `Operator`，拒绝 `Viewer` 403），前端统一 `v-if="isOperatorOrAbove"`；问题 4 导入按钮仅 `Admin`，导出按钮全登录角色可用。
- **Windows / PowerShell 构建与测试约定**：沙箱 `dotnet build` 附带 `-p:UseSharedCompilation=false -m:1`；`dotnet test` 使用 `BypassSandbox: true`；PowerShell 5.1 串联命令用 `; if ($LASTEXITCODE -eq 0) { ... }` 而非 `&&`。
- **中文约定**：所有代码注释、异常提示、操作日志、前端文案均使用中文；日期格式 `YYYY年MM月DD日`。
- **回归基线**：离线全量测试基线（后端 556 + 前端 158 = 714）必须全部保持通过，并为 4 个问题补齐完整单元/API/模拟器/E2E/前端测试。

---

## 阶段划分与文件映射总览

### 子阶段路线图

| 子阶段 | 覆盖问题 | 包含 Task | 独立验收里程碑 |
|---|---|---|---|
| **阶段 10.1（建模器导入导出）** | 问题 4：仓库创建器导入导出 | Task 1 ～ Task 2 | 纯前端零后端依赖；支持 4 种 JSON 格式兼容导入与无损导出、支持 Ctrl+Z 撤销、权限隔离；`npm run typecheck / lint / test:run / build` 全绿 |
| **阶段 10.2（冲突改道与预约根治）** | 问题 3：冲突重找路径失效、重启才恢复 | Task 3 ～ Task 4 | 根治 7 处预约泄漏与改道缺陷（等待释放未用窗口、幽灵物理格清理、计时器不因换键归零、两级避障改道、跨层申请回滚、切桩防漏）；`WcsDemo.Wcs.Tests` 全绿 |
| **阶段 10.3（提升机防坠机与三类任务异步节拍）** | 问题 2：外侧等候防坠机、三类提升机任务异步并行、同层排除提升机格 | Task 5 ～ Task 7 | 模拟器拒绝普通 `MoveTo` 进 `HoistAccess`、`EnterHoist`/`ExitHoist` 1 格进出井道、`LiftSimulator.HasCargo`；WMS/模拟器/前端校验禁止借道 `HoistAccess`；WCS 实现 `EmptyMove`/`CarryShuttle`/`CarryCargo` 与多在途并发调度；后端全量 + 前端建模校验测试全绿 |
| **阶段 10.4（人工介入恢复与收尾）** | 问题 1：设备恢复默认 + 监控大屏改库位/改输送线站台状态（Admin/Operator） | Task 8 ～ Task 10 | 协议与模拟器支持 `ResetDevice` / `SetConveyorState`；WMS/WCS/WebApi 落地权限与活跃任务防护；设备管理页与监控大屏 UI 闭环；前后端全量测试全绿并同步文档 |

### 文件变更总表

- **阶段 10.1（前端建模器导入导出）**：
  - Create: `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutPortability.ts`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/LayoutModelerView.vue`
  - Test: `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutPortability.spec.ts`、`stores/__tests__/layout.spec.ts`、`views/__tests__/LayoutModelerView.spec.ts`
- **阶段 10.2（WCS 冲突改道与空间预约加固）**：
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/RoutePlanner.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`
  - Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs`、`SpaceReservationAndRoutingTests.cs`、`WcsEngineTests.cs`
- **阶段 10.3（提升机防坠机、三类任务异步节拍与同层排除）**：
  - Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs`、`LiftSimulator.cs`、`ShuttleSimulator.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Layout/GridMapBuilder.cs`、`LayoutValidator.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Wms/Grid/WmsGridGraph.cs`、`Services/ReachabilityService.cs`、`Services/WmsLayoutValidator.cs`、`Services/DefaultConveyorAllocationStrategy.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutValidator.ts`
  - Create: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/LiftTaskKind.cs`、`WcsDemoSolution/src/WcsDemo.Wcs/Routing/HoistTaskPolicy.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Topology/WcsGridTopology.cs`、`Routing/RoutePlanner.cs`、`Routing/HoistScheduler.cs`、`Routing/SpaceReservationManager.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs`、`TransferTaskOrchestrator.cs`、`WcsEngine.cs`
  - Test: `WcsDemo.DeviceSimulator.Tests`（`ShuttleHoistTests.cs`、`SimulationWorldTests.cs`、`GridShuttleEndToEndTests.cs`、`LayoutValidatorTests.cs`）、`WcsDemo.Wms.Tests`（`InMemoryWmsTestContext.cs`、`ReachabilityServiceTests.cs`、`WmsLayoutValidatorTests.cs`）、`WcsDemo.Wcs.Tests`（`SpaceReservationAndRoutingTests.cs`、`TransferTaskOrchestratorTests.cs`、`OrchestratorAndBatteryTests.cs`、`WcsEngineTests.cs`、`WcsSimulatorEndToEndTests.cs`）、`WcsDemo.Web`（`layoutValidator.spec.ts`）
- **阶段 10.4（人工介入恢复：设备恢复默认 + 监控大屏修改库位/输送线站台状态）**：
  - Modify: `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/MessageType.cs`、`Protocol/Messages/SystemMessages.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ISimulatedDevice.cs`、`SimulatedDeviceBase.cs`、`ShuttleSimulator.cs`、`LiftSimulator.cs`、`ConveyorSimulator.cs`、`SimulationWorld.cs`、`Networking/ClientSession.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wms/Location.cs`、`Container.cs`、`InventoryTransactionType.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/LocationService.cs`、`ILocationService.cs`（如存在接口定义于同文件）
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Drivers/IDeviceClientManager.cs`、`DeviceClientManager.cs`、`Engine/IWcsEngineControl.cs`、`IWcsControlService.cs`、`WcsControlService.cs`、`WcsEngine.cs`、`Routing/SpaceReservationManager.cs`
  - Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/DevicesController.cs`、`LocationsController.cs`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts`、`src/api/devices.ts`、`src/api/locations.ts`、`src/stores/devices.ts`、`src/views/DevicesView.vue`、`src/views/LiveMonitorView.vue`
  - Test: `WcsDemo.Contracts.Tests`、`WcsDemo.DeviceSimulator.Tests`、`WcsDemo.Wms.Tests`、`WcsDemo.Wcs.Tests`、`WcsDemoWebApi.Tests`、`WcsDemo.Web`（`DevicesView.spec.ts`、`LiveMonitorView.spec.ts`）

---

## 阶段 10.1：仓库建模器 JSON 导入导出（问题 4）

### Task 1: 布局导入导出编解码与严格结构校验 + Store 导入能力

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutPortability.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts:63-170,260-280,770-824`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutPortability.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/layout.spec.ts`

**Interfaces:**
- Consumes: `LayoutDraftModel`, `LayoutDraftDto`, `GridCellKind`, `DeviceKind`（`src/types/layout.ts`）、`toLayoutDraftDto`（`src/api/layouts.ts`）、`GRID_DIR`, `clampConnectivityToBounds`（`src/utils/connectivityCodec.ts`）
- Produces:
  - `LAYOUT_EXPORT_FORMAT = 'wcs-demo-layout'`、`LAYOUT_EXPORT_SCHEMA_VERSION = 1`
  - `LayoutExportFileV1` 接口（封装 `{ format, schemaVersion, exportedAt, sourceVersion, layout: LayoutDraftDto }`）
  - `buildLayoutExportPayload(draft: LayoutDraftModel, sourceVersion?: number | null): LayoutExportFileV1`
  - `formatLayoutExportFileName(warehouseName: string, sourceVersion?: number | null, now?: Date): string`
  - `parseImportedLayoutJson(rawText: string, fallbackWarehouseName?: string): { ok: true; draft: LayoutDraftModel; sourceFormat: 'envelope-v1' | 'draft' | 'api-response' | 'simulator' } | { ok: false; error: string }`
  - `useLayoutStore().importDraft(nextDraft: LayoutDraftModel): void`（压入 `undoStack`、标记 `dirty = true`、重置 `activeLayer = 1` / `selectedCell = null` / `selectedDeviceId = null`）

- [ ] **Step 1: 编写 `layoutPortability.spec.ts` 与 `layout.spec.ts` 失败单测（RED）**

在 `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutPortability.spec.ts` 创建测试，覆盖：
1. `LayoutExportFileV1` 往返导出与导入（100% 无损保留 `warehouseName`、网格 `kind`/`connectivity`、设备端口与电量、充电桩自定义编码、缓冲位容量）。
2. 兼容直接导入 `LayoutDraftDto` / `PublishedLayoutDto`（忽略多余的 `warehouseId`/`currentVersionNumber`/`publishedAt`）。
3. 兼容直接导入 `ApiResponse<PublishedLayoutDto>`（`{ success: true, data: { ... } }`）。
4. 兼容导入设备模拟器 `layout.json` 格式（`warehouse` + `grid.defaultType`/`defaultConnectivity` 稀疏展开 + `deviceType` → `kind` + 自动补全 `chargingStations`/`buffers`）。
5. 省略 `chargingStations` 或 `buffers` 时自动按 `CHG-L{l}-R{r}-C{c}` / `BUF-L{l}-R{r}-C{c}`（`capacity: 1`）补全，避免属性面板空引用。
6. 严格结构拒绝：非法 JSON、非对象根节点、不支持的 `schemaVersion`、`rows/columns/layers` 非正整数或超上限（`> 50` / `layers > 20` / 总格数 `> 10000`）、非法 `kind` / `deviceType`、非法 `connectivity` token（如 `"NorthWest"` 或数值 `99`）、非整数坐标或端口。
7. `formatLayoutExportFileName` 清理 Windows 非法文件名字符（`\/:*?"<>|`）并附加版本与时间戳。

在 `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/layout.spec.ts` 新增 `importDraft` 用例：验证导入后替换 `draft`、重置 `activeLayer = 1` 与选中态、`dirty = true`，且 `undo()` 可完全还原导入前画布、`redo()` 可重做导入。

- [ ] **Step 2: 运行测试验证失败**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web; npm run test:run -- src/utils/__tests__/layoutPortability.spec.ts src/stores/__tests__/layout.spec.ts
```
Expected: FAIL（`layoutPortability.ts` 与 `importDraft` 尚未实现）。

- [ ] **Step 3: 实现 `layoutPortability.ts` 与 `useLayoutStore.importDraft`**

实现要点：
1. `layoutPortability.ts`：
   - 定义合法白名单 `VALID_CELL_KINDS`（`Location`/`Aisle`/`ChargingStation`/`Buffer`/`HoistAccess`/`Conveyor`）、`VALID_DEVICE_KINDS`（`Shuttle`/`Conveyor`/`Lift`）、`DIRECTION_TOKEN_MAP`（`north: 1, east: 2, south: 4, west: 8`）。
   - `parseStrictConnectivity(raw, label)`：支持 `string`（`"None"` 或逗号分隔方向）、`string[]`、`number`（`0..15` 整数）；遇到未知方向词或越界整数立即返回结构错误（不静默忽略）。
   - 格式识别顺序：
     1. 若存在 `format` 或 `schemaVersion`：强制 `format === 'wcs-demo-layout'` 且 `schemaVersion === 1`，取 `root.layout` 解析。
     2. 若存在 `success === true` 且 `data` 为对象：解包 `root.data` 解析为 `'api-response'`。
     3. 若存在 `warehouse` 对象且存在 `grid` 对象且无顶层 `rows`：按 `'simulator'` 解析，先用 `defaultType` / `defaultConnectivity`（按边界钳制）铺底 `1..layers × 1..rows × 1..columns`，再用 `grid.cells` 覆写。
     4. 否则按 `'draft'` 解析顶层 `LayoutDraftDto` / `PublishedLayoutDto`。
   - 尺寸上限保护：`rows` / `columns` ∈ `[1, 50]`，`layers` ∈ `[1, 20]`，`rows * columns * layers <= 10000`。
   - 若 `chargingStations` 或 `buffers` 缺省或为空数组，自动从对应特殊格补全默认编码与容量 `1`；若显式传入非空数组，保留其内容交由 `validateLayoutDraft` 做业务校验提示。
2. `stores/layout.ts`：
   - 新增 `importDraft(nextDraft: LayoutDraftModel): void`：调用 `pushHistory()`、`draft.value = cloneDraft(nextDraft)`、重置 `activeLayer.value = 1` / `selectedCell.value = null` / `selectedDeviceId.value = null`，并导出到 return 对象。

- [ ] **Step 4: 运行测试验证通过并提交**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web; npm run test:run -- src/utils/__tests__/layoutPortability.spec.ts src/stores/__tests__/layout.spec.ts
```
Expected: PASS。

Commit:
```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutPortability.ts WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutPortability.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/layout.spec.ts; if ($LASTEXITCODE -eq 0) { git commit -m "feat(web): add layout JSON portability parser/serializer and store importDraft" }
```

---

### Task 2: 建模器工具栏与视图接入导入/导出按钮与权限控制

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue:6-15,111-145`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/LayoutModelerView.vue:1-100,200-220`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LayoutModelerView.spec.ts`

**Interfaces:**
- Consumes: `buildLayoutExportPayload`, `formatLayoutExportFileName`, `parseImportedLayoutJson`（Task 1）、`useLayoutStore().importDraft`（Task 1）
- Produces:
  - `ModelerToolbar` 新增 emits：`export-layout`、`import-layout`；新增按钮 `data-testid="import-layout-btn"`（仅 Admin 启用）与 `data-testid="export-layout-btn"`（全角色启用）
  - `LayoutModelerView` 新增隐藏文件输入 `data-testid="import-layout-input"`（`accept=".json,application/json"`），单文件上限 `5 MB`，导入后在 `finally` 清空 `input.value = ''` 支持重复导入同名文件

- [ ] **Step 1: 在 `LayoutModelerView.spec.ts` 编写导入/导出与权限单测（RED）**

新增 4 个用例：
1. `Admin` 点击导出按钮触发 JSON Blob 下载（mock `URL.createObjectURL` / `URL.revokeObjectURL` 与 `<a>` click），当草稿无校验错时弹 `ElMessage.success`，存在校验问题时仍允许导出并弹 `ElMessage.warning`。
2. `Admin` 选择合法 JSON 文件导入后，调用 `store.importDraft` 更新画布并弹出成功提示；选择包含业务拓扑告警的合法结构 JSON 时载入草稿并弹出告警提示引导在校验面板修复；选择非法 JSON 或超大文件（> 5MB）时弹 `ElMessage.error` 且不破坏现有 `store.draft`。
3. 重复选择同一文件时 `input.value` 已清空可再次触发导入。
4. `Viewer` / `Operator`（`readOnly === true`）场景下：`export-layout-btn` **可点击**，`import-layout-btn` **禁用**。

- [ ] **Step 2: 运行单测确认失败**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web; npm run test:run -- src/views/__tests__/LayoutModelerView.spec.ts
```
Expected: FAIL（按钮与处理函数尚不存在）。

- [ ] **Step 3: 修改 `ModelerToolbar.vue` 与 `LayoutModelerView.vue`**

1. `ModelerToolbar.vue`：
   - 扩展 `defineEmits` 新增 `(e: 'import-layout'): void` 与 `(e: 'export-layout'): void`。
   - 在右侧操作按钮区（`重置模板` 与 `版本历史` 之间）新增：
     - `<el-button size="small" data-testid="import-layout-btn" :disabled="!isAdmin || store.loading || store.publishing" @click="emit('import-layout')">导入 JSON</el-button>`
     - `<el-button size="small" data-testid="export-layout-btn" :disabled="store.loading" @click="emit('export-layout')">导出 JSON</el-button>`
2. `LayoutModelerView.vue`：
   - 添加 `const importInputRef = ref<HTMLInputElement | null>(null)` 与常量 `MAX_IMPORT_FILE_BYTES = 5 * 1024 * 1024`。
   - `handleExportLayout()`：调用 `buildLayoutExportPayload(store.draft, store.currentPublishedVersion)`，生成 UTF-8 `Blob` 并触发 `<a download>` 下载，完成后 `URL.revokeObjectURL`；根据 `store.validationIssues.length` 给出成功或带告警提示。
   - `triggerImportFile()`：`if (!isAdmin.value) return; importInputRef.value?.click()`。
   - `handleImportFileChange(evt: Event)`：`if (!isAdmin.value) return;` 校验文件存在与大小 ≤ 5MB，读取 `await file.text()`，调用 `parseImportedLayoutJson(text, stripExtension(file.name))`；失败 `ElMessage.error(result.error)`；成功 `store.importDraft(result.draft)` 并按 `store.validationIssues.length` 提示「导入成功，可按 Ctrl+Z 撤销，确认后点击发布布局生效」或「已导入草稿，存在 N 项待修复问题」；`finally` 置 `input.value = ''`。

- [ ] **Step 4: 验证阶段 10.1 全部前端检查通过并提交**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run test:run }
```
Expected: 全部 0 错误，全绿通过。

Commit:
```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue WcsDemoSolution/src/WcsDemo.Web/src/views/LayoutModelerView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LayoutModelerView.spec.ts; if ($LASTEXITCODE -eq 0) { git commit -m "feat(web): add JSON import/export UI and role guards in layout modeler" }
```

---

## 阶段 10.2：穿梭车冲突改道与空间预约泄漏根治（问题 3）

> **根因摘要（已从源码逐行证伪并定位的 7 处缺陷）：**
> 1. **等待冲突时不释放未用 `Window`**：`WcsEngine.cs:1214-1220` 在 `TryAcquireMoveWindow` 失败时未调用 `ReleaseUnusedWindow`，两车静止等待却互锁空前瞻格，改道时 `GetOccupiedCellsByOthers` 将他车静止未用 `Window` 作为 `allowFallbackOnDynamicBlock: false` 硬障碍导致明明有路却算不出；
> 2. **幽灵 `Physical` 物理格永久泄漏**：`SpaceReservationManager.RegisterPhysicalCell`（`L20-35`）登记新格从不清除该设备旧 `Physical` 格，且 `ActiveMoveSession` 重同步/完成未调用 `ReleaseUnusedWindow`，造成空网格永久变“幽灵墙”直至程序重启；
> 3. **冲突键切换重置 60s 改道计时**：`RecordWaitingAsync`（`L1784-1788`）在 `ctx.ResourceWaitKey != resourceKey` 时将 `ResourceWaitSince` 归零，窗口内冲突格变化就永远等不到 60s 改道；
> 4. **故障/离线恢复自锁**：`Fault`/`Offline` 清物理格后他车经过/占格，恢复后 `RegisterPhysicalCell` 静默返回，导致重派时 `i == 0` 起点自锁；
> 5. **跨层 `NeedAcquire` 失败泄漏目标层井道口格 + 固定提升机不重选**：`WcsEngine.cs:967-985` 申请 `HoistShaft` 失败未回滚 `TryAcquireHoistTransfer`；跨层阶段写死 `HoistId`，原提升机堵死时改道无法换选空闲提升机；
> 6. **改道边界缺陷**：动态障碍不区分 `Physical` 与 `Window`、目标格被占引发乒乓改道消耗 `RerouteCount`、改道后仍使用过期 `outboundTargetConveyorId`、原路已通畅时 `SequenceEqual` 误判改道失败；
> 7. **相邻充电桩切桩泄漏**：`WcsEngine.cs:392-397` 仅在 `!atStation` 时释放充电桩锁，相邻桩位切换时旧桩位永久锁死。

### Task 3: `SpaceReservationManager` 根治幽灵物理格与资源清理 + `RoutePlanner` 边界加固

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs:20-175,295-375,475-559`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/RoutePlanner.cs:8-97`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs`

**Interfaces:**
- Consumes: `WcsGridTopology`, `GridCoord`, `ReservationResourceKey`, `ReservationEntry`
- Produces:
  - `SpaceReservationManager.RegisterPhysicalCell(string deviceId, GridCoord coord, long? taskId = null)`：原子移除该设备所有 `key != newKey && Kind == ReservationKind.Physical` 的旧物理格；若 `coord` 已归属该设备本身且 `taskId is null`，保留原 `TaskId` 与 `Direction`（避免周期 `StatusReport` 冲掉移动方向元数据）
  - `SpaceReservationManager.GetPhysicalCellsByOthers(string excludeDeviceId): HashSet<GridCoord>`：仅返回他车 `ReservationKind.Physical` 物理占位格（用于两级改道兜底）
  - `SpaceReservationManager.ReleaseChargingStationsExcept(string deviceId, GridCoord? keepCoord): void`：释放该设备除 `keepCoord` 之外的所有充电桩独占锁
  - `SpaceReservationManager.ReleaseHoistAll(string hoistId): void`：释放指定提升机的全部 `HoistShaft` / `HoistCabin` / `HoistAccess(hoistId, *)` 资源（供阶段 10.4 提升机复位与异常兜底复用）
  - `SpaceReservationManager.AdvanceMoveWindow(string deviceId, GridCoord previousCoord, GridCoord currentCoord, bool clearDirection = false)`：当抵达终点（`clearDirection = true`）时清除 `Direction = StepDirection.None`
  - `RoutePlanner.FindPath(..., bool avoidGoalIfDynamicBlocked = false)`：支持在改道时可选检查终点动态占用，避免对已被他车物理占用的终点反复生成无效改道路径

- [ ] **Step 1: 编写失败单测（RED）**

在 `SpaceReservationManagerTests.cs` 新增 5 个用例：
1. `RegisterPhysicalCell_RemovesPreviousPhysicalCellForSameDevice`：`SHUTTLE-01` 先登记 `(1,2,1)` 再登记 `(1,3,2)`，验证快照中不再存在 `(1,2,1)`，仅保留 `(1,3,2)`（根治幽灵物理格）。
2. `RegisterPhysicalCell_PreservesDirectionAndTaskIdWhenAlreadyOwned`：`SHUTTLE-01` 通过 `TryAcquireMoveWindow` 持有 `(1,2,1)`（`Direction = East, TaskId = 10`）后收到心跳调用 `RegisterPhysicalCell("SHUTTLE-01", (1,2,1))`，验证 `Direction` 与 `TaskId` 不被覆写为 `None/null`。
3. `GetPhysicalCellsByOthers_ExcludesTransientWindowCells`：`SHUTTLE-02` 持有 `(1,2,2)`（`Physical`）与 `(1,2,3)`（`Window`），验证 `GetOccupiedCellsByOthers("SHUTTLE-01")` 返回 2 格而 `GetPhysicalCellsByOthers("SHUTTLE-01")` 仅返回 `(1,2,2)`。
4. `ReleaseChargingStationsExcept_ReleasesOldAdjacentStation`：`SHUTTLE-01` 先占 `CHG1(1,1,3)` 再切至 `CHG2(1,1,4)`，调用 `ReleaseChargingStationsExcept("SHUTTLE-01", (1,1,4))` 后验证 `CHG1` 已释放、`CHG2` 保留。
5. `ReleaseHoistAll_ClearsShaftCabinAndAllLayerAccesses`：同时持有 `HoistShaft`、`HoistCabin`、`HoistAccess(L1/L2)`，调用 `ReleaseHoistAll("LIFT-01")` 后全部清空且不影响 `LIFT-02`。

在 `SpaceReservationAndRoutingTests.cs` 新增用例：
6. `RoutePlanner_WhenAvoidGoalIfDynamicBlockedTrue_ReturnsNullIfGoalBlocked`：验证终点在 `dynamicAvoidCells` 且 `avoidGoalIfDynamicBlocked: true` 时返回 `null`。

- [ ] **Step 2: 运行测试验证失败**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~SpaceReservation"
```
Expected: 编译失败或断言失败（新方法与清理行为尚未实现）。

- [ ] **Step 3: 实现 `SpaceReservationManager.cs` 与 `RoutePlanner.cs` 改动**

1. `SpaceReservationManager.RegisterPhysicalCell`：
```csharp
public void RegisterPhysicalCell(string deviceId, GridCoord coord, long? taskId = null)
{
    var key = ReservationResourceKey.Cell(coord);
    var now = _timeProvider.GetUtcNow();
    lock (_gate)
    {
        // 清理该设备残留的其他 Physical 物理格，避免超时迟到/状态跳转产生永久幽灵障碍
        var stalePhysicalKeys = _reservations
            .Where(kv => kv.Key.Type == ReservationResourceType.Cell
                && kv.Key != key
                && kv.Value.Kind == ReservationKind.Physical
                && string.Equals(kv.Value.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToList();
        foreach (var stale in stalePhysicalKeys)
            _reservations.Remove(stale);

        if (_reservations.TryGetValue(key, out var existing))
        {
            if (!string.Equals(existing.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                return;

            _reservations[key] = existing with
            {
                Kind = ReservationKind.Physical,
                TaskId = taskId ?? existing.TaskId,
                AcquiredAt = now,
            };
            return;
        }

        _reservations[key] = new ReservationEntry(
            key, deviceId, taskId, ReservationKind.Physical, StepDirection.None, now);
    }
}
```
2. 新增 `GetPhysicalCellsByOthers(string excludeDeviceId)`：过滤 `e.Resource.Type == ReservationResourceType.Cell && e.Kind == ReservationKind.Physical && !Equals(e.DeviceId, excludeDeviceId)`。
3. 新增 `ReleaseChargingStationsExcept(string deviceId, GridCoord? keepCoord)` 与 `ReleaseHoistAll(string hoistId)`（清理 `HoistShaft(hoistId)`、`HoistCabin(hoistId)` 与所有 `Type == HoistAccess && HoistId == hoistId`）。
4. `AdvanceMoveWindow` 新增可选参数 `bool clearDirection = false`，为 `true` 时将 `Direction` 置为 `StepDirection.None`。
5. `RoutePlanner.FindPath` / `RunBfs` 新增可选参数 `bool avoidGoalIfDynamicBlocked = false`（默认 `false` 保持向后兼容），在 `next == goal` 分支增加 `if (avoidGoalIfDynamicBlocked && dynamicAvoidCells is not null && dynamicAvoidCells.Contains(next)) continue;`。

- [ ] **Step 4: 运行测试验证通过并提交**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~SpaceReservation"
```
Expected: 全部通过。

Commit:
```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs WcsDemoSolution/src/WcsDemo.Wcs/Routing/RoutePlanner.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationManagerTests.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs; if ($LASTEXITCODE -eq 0) { git commit -m "fix(wcs): prevent phantom physical cell leaks and add physical-only obstacle query" }
```

---

### Task 4: `WcsEngine` 根治冲突等待死锁、计时器重置、两级改道与预约回滚

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:364-420,498-516,962-1003,1092-1330,1445-1465,1625-1668,1777-1818`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`

**Interfaces:**
- Consumes: Task 3 新增的 `GetPhysicalCellsByOthers`, `ReleaseChargingStationsExcept`, `RegisterPhysicalCell` 新语义, `RoutePlanner.FindPath(..., avoidGoalIfDynamicBlocked)`
- Produces:
  - 冲突等待零残留窗口语义：任意等待前释放未用前瞻 `Window`
  - 稳定等待计时器：`RecordWaitingAsync` 同一等待周期内变更 `resourceKey` 不重置 `ResourceWaitSince`
  - 两级避障改道策略：Tier 1 避让全量他车占用（Physical + Window + 占线输送线）→ Tier 2 避让真实物理占位（Physical + 占线输送线，绕过瞬时移动窗口），且自动识别原路已通畅与目标格物理被占场景

- [ ] **Step 1: 在 `WcsEngineTests.cs` 编写 5 个复现问题 3 的失败回归测试（RED）**

1. `HeadOnShuttlesWaiting_ReleaseUnusedWindowsAndRerouteSuccessfully`：两台穿梭车相向行驶在中间格发生窗口冲突，验证等待期间两车均释放未用前瞻 `Window`（只保留自身 `Physical` 格），推进 60s 后至少一台成功改道绕行并完成任务（不再互相锁死报“无可用无冲突替代路径”）。
2. `LateStatusReportAfterStepTimeout_DoesNotLeavePhantomPhysicalCellBlockingOtherShuttle`：车 A 在格 X 发 `MoveTo(Y)` 后触发 `STEP_TIMEOUT`，随后车 A 上报位于 Y；验证车 B 寻路经过 X 完全不受幽灵格阻挡。
3. `WaitingResourceKeyChanges_DoesNotReset60sRerouteTimer`：车 A 0s 时因 `Cell(1,2,2)` 等待，35s 时冲突键变为 `Cell(1,2,3)`，再推进 26s（总计 61s）时立刻触发改道（不再因换键把计时器重置到 35s）。
4. `Reroute_SucceedsViaTier2WhenOtherShuttleTransientWindowCoversDetour`：车 B 处于 `Physical(B0) + Window(B1, B2)`，绕行路需经过空网格 `B2`（非车体所在格）；验证 Tier 1 找不到时 Tier 2 能基于真实 `Physical` 障碍算出绕行路且首步无物理冲突。
5. `HoistNeedAcquireShaftConflict_RollsBackHoistTransferAndTargetCell`：车 A 在 `NeedAcquire` 申请 `TryAcquireHoistShaft` 失败时，验证自动回滚 `HoistCabin`/`HoistAccess`/`Cell(TargetAccess)`，目标层其他穿梭车不受泄漏格阻塞。

- [ ] **Step 2: 运行新增测试确认失败**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~HeadOnShuttlesWaiting|FullyQualifiedName~LateStatusReportAfterStepTimeout|FullyQualifiedName~WaitingResourceKeyChanges|FullyQualifiedName~Reroute_SucceedsViaTier2|FullyQualifiedName~HoistNeedAcquireShaftConflict"
```
Expected: FAIL（全部复现原 Bug）。

- [ ] **Step 3: 逐项修复 `WcsEngine.cs`**

1. **`ProcessShuttleMoveStageAsync`（L1105-1248）**：
   - 先调用 `_reservations.RegisterPhysicalCell(move.ShuttleId, currentCoord, ctx.TaskId)` 确保从故障/离线恢复的车在原格空出后第一时间收回自身物理占位（修复 Bug 4）。
   - 早退 `currentCoord == move.Target` 与 `ActiveMoveSession` 重同步裁切/置空前，均调用 `_reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord)`（修复 Bug 2）。
   - `TryAcquireMoveWindow` 失败进入等待前，**立即调用 `_reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord)`**（修复 Bug 1）。
   - `TryAcquireMoveWindow` 改道成功后，基于更新后的 `session.RemainingPath` 重新计算 `outboundTargetConveyorId`（修复 Bug 6 过期局部变量）。
2. **`HandleTaskCompletedAsync`（L505-514）与 `CompleteActiveTaskAsync`（L1629-1668）**：
   - 移动段抵达目标格（`session.RemainingPath.Count <= 1`）时调用 `AdvanceMoveWindow(..., clearDirection: true)` + `ReleaseUnusedWindow(moveStage.ShuttleId, curr)`；任务终结时若 `!InHoist` 且有位置则兜底 `ReleaseUnusedWindow`。
3. **`TryHandleMoveWaitTimeoutAsync`（L1261-1330）**：
   - 释放未用窗口 `ReleaseUnusedWindow(move.ShuttleId, currentCoord)`。
   - **原路畅通快检**：若 `ctx.ActiveMoveSession is not null` 且当前原路径即可通过 `TryAcquireMoveWindow` 试探（或新路径与原路径一致且可立即获取窗口），直接 `ClearWaiting(ctx); return true;` 恢复行驶，不误记改道失败。
   - **目标格物理被占保护**：计算 `otherPhysical = _reservations.GetPhysicalCellsByOthers(move.ShuttleId)`，若 `otherPhysical.Contains(move.Target)` 且目标就在相邻/窗口内，仅重置 `ctx.ResourceWaitSince = now` 继续等待目标格释放，避免无意义消耗 `RerouteCount`。
   - **两级避障寻路**：
     - Tier 1：`dynamicAvoidAll = GetOccupiedCellsByOthers(shuttleId) ∪ OccupiedConveyorCoords`，调用 `FindPath(..., dynamicAvoidAll, preferConflictFree: true, allowFallbackOnDynamicBlock: false, avoidGoalIfDynamicBlocked: true)`。
     - Tier 2（Tier 1 为 `null` 时）：`dynamicAvoidPhysical = otherPhysical ∪ OccupiedConveyorCoords`，调用 `FindPath(..., dynamicAvoidPhysical, preferConflictFree: true, allowFallbackOnDynamicBlock: false, avoidGoalIfDynamicBlocked: true)`；若找到路径且 `newPath[1]` 不在 `otherPhysical` 中，采纳该路径（允许绕过他车瞬时前瞻窗）。
     - 若初始 `ctx.ActiveMoveSession is null` 且 Tier 2 仍为 `null`，允许回退 `allowFallbackOnDynamicBlock: true` 建立基础会话以便后续逐步推进。
4. **`RecordWaitingAsync`（L1777-1802）**：
   - 仅当 `!ctx.ResourceWaitSince.HasValue` 时写入 `ctx.ResourceWaitSince = now`；当 `ctx.ResourceWaitKey != resourceKey` 时仅更新 `ctx.ResourceWaitKey = resourceKey`、刷新 `LastWaitNotifyAt` 并追加一条 `TaskEvent`，**绝不重置 `ResourceWaitSince`**（修复 Bug 3）。
5. **`ProcessHoistTransferStageAsync`（L967-985）**：
   - `TryAcquireHoistShaft` 失败时立即调用 `_reservations.ReleaseHoistTransfer(hoist.ShuttleId, hoist.HoistId, hoist.TargetLayer, keepPhysicalCoord: null)` 回滚（修复 Bug 5 预约泄漏）。
6. **`HandleStatusReportedAsync`（L385-398）与 `DispatchQueuedTasksAsync`（L1453）**：
   - 充电状态更新时调用 `_reservations.ReleaseChargingStationsExcept(runtime.DeviceId, keepCoord: isChargingOrFullOnStation ? coord : null)`；派发任意非 `Charge` 任务时释放该车旧充电桩锁（修复 Bug 7）。

- [ ] **Step 4: 运行 WCS 全部测试验证通过并提交**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj
```
Expected: 原有 63 个 + 新增测试全部通过，0 失败。

Commit:
```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs; if ($LASTEXITCODE -eq 0) { git commit -m "fix(wcs): fix shuttle conflict rerouting deadlocks, timer reset, and reservation leaks" }
```

---

## 阶段 10.3：提升机防坠机逻辑、三类任务异步节拍与同层寻路排除（问题 2）

> **核心设计裁决（严格对齐用户需求）：**
> 1. **防坠机硬约束（模拟器 + WCS 双层守护）**：
>    - 穿梭车**绝不允许**通过普通 `MoveTo` / `Fetch` / `Store` 进入或途经 `HoistAccess` 提升机格；模拟器 `ShuttleSimulator` 直接以 `HOIST_ACCESS_FORBIDDEN` 拒绝。
>    - 跨层时穿梭车必须停在提升机格**外侧相邻非 `HoistAccess` 等候格**，待提升机到达本层、空闲且无车无货后，下发 `EnterHoist(hoistId)` 移动 1 格驶入轿厢；升降到达目标层且提升机空闲后，下发 `ExitHoist(exitRow, exitCol)` 移动 1 格驶出至目标层外侧非 `HoistAccess` 格。
> 2. **三类提升机任务（由 WCS 统一调度与校验）**：
>    - `EmptyMove`（空箱升降）：只要提升机 `Idle` 且轿厢内**无穿梭车且无货物**即可立刻下发，**无需等待穿梭车到达井道外侧格**，与穿梭车前往等候格**异步并行**！
>    - `CarryShuttle`（载车升降）：必须等目标穿梭车已进入该提升机（`InHoist && HoistId == hoistId`）且穿梭车处于 `Idle`（且无穿梭车在途步骤）时才下发升降！
>    - `CarryCargo`（载货升降，预留）：必须等轿厢内有货（`lift.IsLoaded == true`）且轿厢内**无穿梭车**、提升机 `Idle` 时才下发升降（用于未来提升机仅载货、穿梭车不跨层策略）。
>    - **提升机 `DeviceStatus.IsLoaded` 语义澄清**：经全仓检索无任何代码/测试依赖 `Lift.IsLoaded` 表示载车（载车由穿梭车 `InHoist` + `HoistId` 与 WCS `HoistCabin` 表达），因此 `LiftSimulator` 显式维护 `HasCargo` 并令 `SnapshotCore().IsLoaded = HasCargo`，零协议变更清晰区分“箱内有货”与“箱内有车”。
> 3. **同层任务排除提升机格**：
>    - WCS `RoutePlanner` 默认 `allowHoistAccess = false`（仅允许起点自身为 `HoistAccess` 用于历史快照逃逸）；WMS `WmsGridGraph` 与三端布局校验器均禁止同层借道 `HoistAccess`，仅允许在跨层换层锚点进入/离开 `HoistAccess`，且要求每个 `HoistAccess` 至少有一个非 `HoistAccess` 联通邻格。

### Task 5: `DeviceSimulator` 防坠机与三态语义升级（`ShuttleSimulator` / `LiftSimulator` / `SimulationWorld`）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs:7-124`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/LiftSimulator.cs:8-60`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs:39-165`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/ShuttleHoistTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/SimulationWorldTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/GridShuttleEndToEndTests.cs`

**Interfaces:**
- Consumes: `GridMap.GetCell`, `GridMap.CanMove`, `GridMap.FindPath`, `GridCellType.HoistAccess`
- Produces:
  - `LiftSimulator.HasCargo`（`bool`）与 `LiftSimulator.SetCargo(bool hasCargo)`；`LiftSimulator.SnapshotCore()` 返回 `IsLoaded: HasCargo`；`LiftSimulator.TryPlan(MoveTo)` 增加互锁：若 `_world?.FindLoadedShuttle(DeviceId) is { State: not DeviceState.Idle }` 抛出 `CommandRejectedException("SHUTTLE_BUSY_IN_HOIST", ...)`
  - `ShuttleSimulator.TryPlan(MoveTo / Fetch / Store)`：校验 `path` 中除 `path[0]` 外任何一格为 `GridCellType.HoistAccess` 时抛出 `CommandRejectedException("HOIST_ACCESS_FORBIDDEN", "普通移动不可进入提升机格，请通过 EnterHoist 进梯")`
  - `ShuttleSimulator.PlanEnterHoist`：要求 `!InHoist`、提升机 `Idle` 且 `lift.CurrentPosition.Layer == CurrentPosition.Layer`（否则 `LIFT_NOT_AT_LAYER`）、`!lift.HasCargo`（否则 `HOIST_HAS_CARGO`）、`_world.FindLoadedShuttle(hoistId) is null`、穿梭车位于与 `lift.CurrentPosition` 联通的非 `HoistAccess` 相邻格（`!IsHoistAccess(CurrentPosition) && _grid.CanMove(CurrentPosition, lift.CurrentPosition)`，否则 `NOT_ADJACENT_TO_HOIST`）；执行期间耗时 `TravelSecondsPerCell`、耗电 `BatteryDrainPerCell`，完成后位置推进至 `lift.CurrentPosition` 并置 `InHoist = true, HoistId = hoistId`
  - `ShuttleSimulator.PlanExitHoist`：要求 `InHoist`、提升机 `Idle`、目标格与当前格同层且为联通的非 `HoistAccess` 相邻格（`!IsHoistAccess(target) && _grid.CanMove(CurrentPosition, target)`，否则拒绝 `INVALID_EXIT_TARGET`），完成后位置移至目标外侧格并置 `InHoist = false, HoistId = null`

- [ ] **Step 1: 编写/更新模拟器失败单测（RED）**

在 `ShuttleHoistTests.cs` 新增并更新用例：
1. `MoveTo_IntoOrThroughHoistAccess_IsRejectedWithHoistAccessForbidden`：穿梭车从 `(2,1,1)` 发 `MoveTo(1,1)` 或尝试借道 `(1,1)` 移动到 `(1,2)`（当只有经 `(1,1)` 联通时）均被 `HOIST_ACCESS_FORBIDDEN` 拒绝。
2. `EnterHoist_FromAdjacentOutsideCell_SucceedsWhenLiftAtSameLayer_AndRejectsWhenLiftOnOtherLayer`：提升机在 L2 时穿梭车在 `(2,1,1)` 发 `EnterHoist("LIFT-01")` 返回 `LIFT_NOT_AT_LAYER`；提升机移到 L1 后发 `EnterHoist` 成功并在完成后移动至 `(1,1,1)`、`InHoist = true`。
3. `EnterHoist_RejectsWhenLiftHasCargo`：`lift.SetCargo(true)` 时穿梭车发 `EnterHoist` 被 `HOIST_HAS_CARGO` 拒绝，且 `lift.Snapshot().IsLoaded == true`。
4. `ExitHoist_ToHoistAccessCellItself_IsRejected_AndExitToAdjacentOutsideCellSucceeds`：`ExitHoist(1, 1)`（停在井道格本身）被拒绝；`ExitHoist(2, 1)` 成功离开井道至 `(2,1,2)`、`InHoist = false`。
5. `LiftMoveTo_WhileLoadedShuttleIsExiting_IsRejectedWithShuttleBusyInHoist`：穿梭车处于 `ExitHoist` 执行中（`Busy`），提升机收到 `MoveTo` 被 `SHUTTLE_BUSY_IN_HOIST` 拒绝。
6. 同步更新 `ShuttleHoistTests.cs`、`SimulationWorldTests.cs`、`GridShuttleEndToEndTests.cs` 中旧测试里“先 `MoveTo(1,1)` 站进井道口再 `EnterHoist`”及 `Shuttle_MovesSegmentBySegment` 经过 `(1,1)` 的坐标为外侧合法坐标 `(2,1) -> EnterHoist -> Lift.MoveTo(2) -> ExitHoist(2,1)` 与 `(2,1) -> (2,2) -> (1,2)`。

- [ ] **Step 2: 运行模拟器测试确认失败**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj
```
Expected: 新增防坠机与载货校验测试 FAIL。

- [ ] **Step 3: 实现 `SimulationWorld.cs`、`LiftSimulator.cs`、`ShuttleSimulator.cs`**

1. `SimulationWorld.cs`：新增 `FindLiftAt(int row, int column)` 与 `UnbindByHoist(string hoistId)`（供 Task 8 复用）。
2. `LiftSimulator.cs`：
   - 新增 `private bool _hasCargo;`、`public bool HasCargo`、`public void SetCargo(bool hasCargo)`（带 `_gate` 同步）。
   - `TryPlan` 中增加检查：`if (_world?.FindLoadedShuttle(DeviceId) is { State: not DeviceState.Idle }) throw new CommandRejectedException("SHUTTLE_BUSY_IN_HOIST", "轿厢内穿梭车正在作业，禁止升降");`。
   - `SnapshotCore()` 改为 `IsLoaded: HasCargo`。
3. `ShuttleSimulator.cs`：
   - `TryPlan` 的 `MoveTo`/`Fetch`/`Store` 分支在计算 `path = _grid.FindPath(CurrentPosition, target)` 后检查 `path.Skip(1).Any(p => _grid.GetCell(p).Type == GridCellType.HoistAccess)`，命中即抛出 `CommandRejectedException("HOIST_ACCESS_FORBIDDEN", ...)`。
   - `PlanEnterHoist`：改为校验提升机同层（`lift.CurrentPosition.Layer == CurrentPosition.Layer`）、空闲、无货（`!lift.HasCargo`）、无载车、且当前车位于非 `HoistAccess` 联通邻格（`_grid.GetCell(CurrentPosition).Type != GridCellType.HoistAccess && _grid.CanMove(CurrentPosition, lift.CurrentPosition)`），`TargetPosition = lift.CurrentPosition`。
   - `PlanExitHoist`：改为校验目标格为同层非 `HoistAccess` 且与 `CurrentPosition` 一步相邻联通（`_grid.GetCell(target).Type != GridCellType.HoistAccess && _grid.CanMove(CurrentPosition, target)`）。

- [ ] **Step 4: 运行模拟器测试验证通过并提交**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj
```
Expected: 全部通过（0 失败）。

Commit:
```powershell
git add WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/LiftSimulator.cs WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/; if ($LASTEXITCODE -eq 0) { git commit -m "feat(simulator): enforce outside-hoist wait safety, 1-cell enter/exit, and lift cargo state" }
```

---

### Task 6: WMS 可达性与三端布局校验器排除同层借道 `HoistAccess`

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Grid/WmsGridGraph.cs:126-320`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/ReachabilityService.cs:144-240,380-520,720-760`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/DefaultConveyorAllocationStrategy.cs:130-175`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/WmsLayoutValidator.cs:448-501`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Layout/GridMapBuilder.cs:224-266`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Layout/LayoutValidator.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutValidator.ts:484-611`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/TestDoubles/InMemoryWmsTestContext.cs:159-212`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/ReachabilityServiceTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/WmsLayoutValidatorTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/LayoutValidatorTests.cs`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutValidator.spec.ts`

**Interfaces:**
- Consumes: `GridCellKind.HoistAccess`, `GridCellType.HoistAccess`, `'HoistAccess'`
- Produces:
  - `WmsGridGraph.IsHoistAccess(GridCoord coord): bool`
  - `WmsGridGraph.CanEmptyShuttleReach(start, goal, bool allowHoistAccessGoal = false)`、`FindEmptyShuttleDistance(start, goal, bool allowHoistAccessGoal = false)`、`FindMinBlockerChain(start, goal, occupied, bool allowHoistAccessGoal = false)`：均**永不将 `HoistAccess` 作为同层中转途经格**（`next != goal && IsHoistAccess(next) => skip`）；当 `allowHoistAccessGoal == false` 时亦禁止以 `HoistAccess` 为终点
  - 三端跨层可达性 BFS（`WmsGridGraph.GetEmptyShuttleReachableAcrossLayers`、`GridMapBuilder`、`layoutValidator.ts`）：以 `(coord, enteredViaLift)` 状态区分——同层移动进入 `HoistAccess` 后**只能垂直跃迁到其他层的配对 `HoistAccess`**，不能继续在同层走出到另一邻格；垂直跃迁落到目标层 `HoistAccess` 后方可走出到目标层非 `HoistAccess` 邻格
  - 三端布局校验器：额外校验每个 `HoistAccess` 格在本层至少存在 1 个联通的非 `HoistAccess` 邻格（确保有外侧等候/驶出格）

- [ ] **Step 1: 编写三端失败单测与适配旧桥接测试布局（RED）**

1. 在 `WmsLayoutValidatorTests.cs`、`DeviceSimulator.Tests/LayoutValidatorTests.cs`、`WcsDemo.Web/src/utils/__tests__/layoutValidator.spec.ts` 各新增 2 个用例：
   - 当某库位只能通过“同层横穿 `HoistAccess` 格”到达时，布局校验必须报错（不可达）。
   - 当某 `HoistAccess` 格没有联通任何非 `HoistAccess` 邻格（例如仅与另一 `HoistAccess` 相连）时，布局校验必须报错。
2. 在 `ReachabilityServiceTests.cs` 新增用例：`SameLayerReachability_DoesNotTraverseThroughHoistAccess`（验证同层移库/缓冲位寻路与清障不会借道 `HoistAccess`）。
3. 同步更新两处历史测试夹具（消除其把 `HoistAccess` 当同层唯一桥梁的旧假设）：
   - `InMemoryWmsTestContext.cs:159-212`（`SeedBlindAlleyLayoutAsync`）：1 层断头巷道测试布局中，`(1,1,1)` 是 `CONVEYOR-01` 入口且该测试本为单层仓，将 `(1,1,1)` 格类型由 `HoistAccess` 改为 `Conveyor`（移出多余的虚拟 `LIFT-01` 或将 `LIFT-01` 改置非桥梁位置），使所有 ~20 个清障/恢复单测仍测试真实断头巷道且不再把提升机当同层通道。
   - `ReachabilityServiceTests.cs:461-541`（`SeedCrossLayerConveyorBottleneckLayoutAsync`）：第 2 层缓冲位连到非 `HoistAccess` 过道（如在 L2 Row 3 设过道与缓冲位，与 L1 对称），避免 L2 清障必须穿过 `(2,1,1)` 井道口。

- [ ] **Step 2: 运行 WMS / Simulator / Web 校验测试确认新用例失败**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter "FullyQualifiedName~WmsLayoutValidatorTests|FullyQualifiedName~ReachabilityServiceTests"
```
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web; npm run test:run -- src/utils/__tests__/layoutValidator.spec.ts
```
Expected: 新增用例 FAIL。

- [ ] **Step 3: 实现 WMS、Simulator、Web 三端排除同层 `HoistAccess` 借道逻辑**

1. `WmsGridGraph.cs`：
   - 新增 `IsHoistAccess(GridCoord coord)`。
   - 在 `CanEmptyShuttleReach`、`FindEmptyShuttleDistance`、`FindMinBlockerChain` 中增加 `bool allowHoistAccessGoal = false`：
     - `if (next != goal && IsHoistAccess(next)) continue;`
     - `if (next == goal && !allowHoistAccessGoal && IsHoistAccess(next)) continue;`
   - 在 `GetEmptyShuttleReachableAcrossLayers` 中使用队列状态 `(GridCoord Coord, bool CanExitHorizontally)`：
     - 起点入队 `(start, true)`；
     - 仅当 `CanExitHorizontally` 时扩展同层 `GetNeighbors(coord)`：若邻居 `IsHoistAccess(next)`，将其以 `(next, CanExitHorizontally: false)` 入队（允许进梯跨层，但禁止再横向走出到同层其他格）；否则以 `(next, true)` 入队。
     - 当 `IsHoistAccess(coord)` 时，向该提升机其他层的 `HoistAccess` 扩展 `(otherLayerHoist, CanExitHorizontally: true)`（落到目标层后可走出井道）。
2. `ReachabilityService.cs` & `DefaultConveyorAllocationStrategy.cs`：
   - 跨层段（去源层井道口 `convHoist` / `hoistOnSource`）传 `allowHoistAccessGoal: true`；同层段（同层移库、同层进缓冲位、缓冲位恢复、同层输送线距离）传 `allowHoistAccessGoal: false`。
3. `WmsLayoutValidator.cs`、`DeviceSimulator/Layout/GridMapBuilder.cs`、`DeviceSimulator/Layout/LayoutValidator.cs`、`WcsDemo.Web/src/utils/layoutValidator.ts`：
   - 三端同步采用相同的 `(coord, canExitHorizontally)` 跨层可达性 BFS，并校验每个 `HoistAccess` 格至少连接 1 个非 `HoistAccess` 邻格。

- [ ] **Step 4: 运行 WMS / Simulator / Web 测试验证通过并提交**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj }
```
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web; npm run test:run -- src/utils/__tests__/layoutValidator.spec.ts
```
Expected: 全部通过。

Commit:
```powershell
git add WcsDemoSolution/src/WcsDemo.Wms/ WcsDemoSolution/src/WcsDemo.DeviceSimulator/Layout/ WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutValidator.ts WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutValidator.spec.ts WcsDemoSolution/tests/WcsDemo.Wms.Tests/ WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/; if ($LASTEXITCODE -eq 0) { git commit -m "feat(wms,simulator,web): exclude HoistAccess from same-layer pathfinding and reachability" }
```

---

### Task 7: WCS 三类提升机任务策略、多在途并发调度与外侧等候异步跨层编排

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/LiftTaskKind.cs`
- Create: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/HoistTaskPolicy.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Topology/WcsGridTopology.cs:310-325`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/RoutePlanner.cs:8-97`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/HoistScheduler.cs:7-87`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs:172-320`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs:17-152`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs:140-210,430-470`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:345-610,695-1095,1670-1765`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TransferTaskOrchestratorTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/OrchestratorAndBatteryTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`

**Interfaces:**
- Consumes: Task 3–6 的 `SpaceReservationManager`、模拟器 1 格进出提升机协议与 `LiftSimulator.HasCargo`
- Produces:
  - `WcsGridTopology.IsHoistAccess(GridCoord coord): bool`、`GetHoistWaitingCells(string hoistId, int layer): IReadOnlyList<GridCoord>`（返回与 `HoistAccess` 联通的全部非 `HoistAccess` 同层邻格）
  - `RoutePlanner.FindPath(..., bool allowHoistAccess = false)`：默认同层寻路排除全部 `HoistAccess` 格（起点自身若已是 `HoistAccess` 允许迈出逃逸）
  - `LiftTaskKind` 枚举：`EmptyMove`（空箱升降）、`CarryShuttle`（载车升降）、`CarryCargo`（载货升降，预留）
  - `HoistTaskPolicy.CanDispatchLiftMove(LiftTaskKind kind, string hoistId, string? expectedShuttleId, DeviceStateStore stateStore, SpaceReservationManager reservations, out string? waitReason): bool`
  - `HoistSelection(string HoistId, GridCoord SourceAccess, GridCoord SourceWaitingCoord, GridCoord TargetAccess, GridCoord TargetExitCoord, int Score)`：`HoistScheduler.SelectBestHoist` 改为寻路至源层外侧等候格 `SourceWaitingCoord`，同时校验目标层存在可达的 `TargetExitCoord`（且传入 `targetCoord` 验证目标层 `TargetExitCoord -> targetCoord` 可达）
  - `InFlightStep(long StepId, string DeviceId, string CorrelationId, string Command, DateTimeOffset DispatchedAt)` 与 `TaskExecutionContext.InFlightSteps`（按 `CorrelationId` 索引，支持同一任务同时下发 1 条穿梭车指令 + 1 条提升机指令）
  - `LiftMoveStage(string HoistId, int TargetLayer, GridCoord TargetAccessCoord, string? AllowedShuttleAtTargetAccess, LiftTaskKind Kind = LiftTaskKind.EmptyMove, string? ExpectedShuttleId = null)`
  - `HoistTransferStage(string ShuttleId, string HoistId, int SourceLayer, int TargetLayer, GridCoord SourceAccess, GridCoord SourceWaitingCoord, GridCoord TargetAccess, GridCoord TargetExitCoord, bool IsLoaded)`，子状态机：
    - `ApproachingAndCallingLift`（**异步并发阶段**：穿梭车按格移动到 `SourceWaitingCoord` 的同时，提升机按 `LiftTaskKind.EmptyMove` 立即空箱升降到 `SourceLayer`，互不干等！且等待超时支持重选空闲提升机/外侧等候格）
    - `EnteringHoist`（双到位后锁定轿厢并下发 `SHUTTLE.EnterHoist(hoistId)` 移动 1 格进梯）
    - `WaitingLiftAcquire`（按 `LiftTaskKind.CarryShuttle` 校验穿梭车已在轿厢且 `Idle`，锁定 `HoistShaft` + `HoistAccess(TargetLayer)` + 可用外侧出梯格 `TargetExitCoord`）
    - `MovingLift`（下发 `LIFT.MoveTo(TargetLayer)`）
    - `ExitingHoist`（提升机到达并 `Idle` 后下发 `SHUTTLE.ExitHoist(TargetExitCoord)` 移动 1 格出梯至外侧格，释放轿厢与井道口，保留 `TargetExitCoord` 物理格）
  - `ShuttleExitHoistStage`（重启恢复）：`ExitCoord` 改为目标层外侧非 `HoistAccess` 格

- [ ] **Step 1: 编写失败单测（RED）**

1. `SpaceReservationAndRoutingTests.cs` 新增：
   - `RoutePlanner_ExcludesHoistAccessByDefault_InSameLayerPathfinding`：即使途经 `HoistAccess` 更短，同层寻路必须绕过 `HoistAccess`；起点若在 `HoistAccess` 上可成功逃逸到非 `HoistAccess` 终点。
   - `HoistTaskPolicy_EnforcesEmptyMove_CarryShuttle_AndCarryCargoPreconditions`：
     - `EmptyMove`：提升机 `Idle`、无车、无货（无论穿梭车是否在远处）返回 `true`；若箱内有车或 `lift.IsLoaded == true` 或提升机 `Busy` 返回 `false`。
     - `CarryShuttle`：仅当目标穿梭车 `InHoist && HoistId == hoistId && State == Idle` 且提升机 `Idle` 返回 `true`；穿梭车 `Busy` 或不在轿厢返回 `false`。
     - `CarryCargo`（预留）：仅当 `lift.IsLoaded == true` 且箱内无穿梭车且提升机 `Idle` 返回 `true`；箱内有车或无货返回 `false`。
2. `WcsEngineTests.cs` 新增：
   - `CrossLayerMove_DispatchesShuttleApproachAndLiftEmptyMoveAsynchronously`：穿梭车在 L1 `(3,2,1)`、提升机在 L2 `(1,1,2)`；跨层任务启动后验证在**穿梭车尚未到达外侧等候格 `(2,1,1)` 之前**，`LIFT-01` 就已经并发收到了 `MoveTo(layer=1)` 指令，且穿梭车全程未收到 `MoveTo(1,1)`（防坠机）！
   - `CrossLayerMove_WaitsOutsideHoistUntilLiftArrivesAtSourceLayer`：提升机仍在 L2 未到位时，穿梭车停在外侧格 `(2,1,1)` 等待，绝不提前发 `EnterHoist` 或 `MoveTo(1,1)`；直到 `LIFT-01` 完成到 L1 上报 `Idle`，才发 `EnterHoist("LIFT-01")`；直到穿梭车上报 `InHoist=true, State=Idle`，才发 `LIFT-01 MoveTo(layer=2)`；到 L2 后发 `ExitHoist(2,1)` 驶出至外侧格。
   - `LiftMoveStage_CarryCargo_DispatchesOnlyWhenLiftHasCargoAndNoShuttle`：验证预留的 `LiftMoveStage(..., Kind: LiftTaskKind.CarryCargo)` 在无货或有车时等待，仅在 `lift.IsLoaded == true && !hasShuttle` 时下发 `LIFT.MoveTo`。
   - `CrossLayerApproach_WaitTimeout_ReselectsIdleAlternativeHoist`：原定 `LIFT-01` 被长占时，60s 超时重选空闲的 `LIFT-02` 完成跨层任务（同时根治问题 3 的 Bug 5）。
3. 同步更新既有测试（`WcsEngineTests.cs` 中 `WaitTimeout60s_ReleasesWindowAndReroutesAroundBlocker` 等原用 `HoistAccess` 作为起终点的同层用例，以及跨层测试中的模拟驱动回调以匹配外侧格 `EnterHoist` + `ExitHoist(outsideCoord)` 节拍；`TransferTaskOrchestratorTests.cs`、`OrchestratorAndBatteryTests.cs` 适配新 `HoistTransferStage` 字段）。

- [ ] **Step 2: 运行 WCS 测试确认失败**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~HoistTaskPolicy|FullyQualifiedName~CrossLayerMove_DispatchesShuttleApproachAndLiftEmptyMoveAsynchronously|FullyQualifiedName~RoutePlanner_ExcludesHoistAccessByDefault"
```
Expected: 编译失败或断言失败。

- [ ] **Step 3: 实现 WCS 拓扑、策略、编排与多在途异步引擎**

1. `WcsGridTopology.cs`：新增 `IsHoistAccess(GridCoord coord)` 与 `GetHoistWaitingCells(string hoistId, int layer)`（按行列稳定排序返回非 `HoistAccess` 邻格）。
2. `RoutePlanner.cs`：新增 `bool allowHoistAccess = false`，在 `RunBfs` 循环开头加入 `if (!allowHoistAccess && topology.IsHoistAccess(next)) continue;`。
3. 新建 `LiftTaskKind.cs` 与 `HoistTaskPolicy.cs`：完整实现 `EmptyMove`、`CarryShuttle`、`CarryCargo` 三个前置条件判定（读取 `DeviceStateStore` 中提升机与所有穿梭车状态 + `SpaceReservationManager`）。
4. `HoistScheduler.cs`：扩展 `SelectBestHoist` 接收可选 `GridCoord? targetCoord = null`：
   - 对每台可用提升机枚举 `GetHoistWaitingCells(lift.DeviceId, sourceLayer)`，用 `RoutePlanner.FindPath(..., allowHoistAccess: false)` 找到最短源层外侧等候格 `SourceWaitingCoord`；
   - 枚举 `GetHoistWaitingCells(lift.DeviceId, targetLayer)`，选择到 `targetCoord` 最短可达的外侧出梯格 `TargetExitCoord`（确保目标层真的能出梯并到达目标！）。
5. `ExecutionStage.cs`：
   - 定义 `InFlightStep`、`TaskExecutionContext.InFlightSteps`（兼容辅助属性与按 `DeviceId`/`CorrelationId` 检索）。
   - `LiftMoveStage` 增加 `LiftTaskKind Kind = LiftTaskKind.EmptyMove, string? ExpectedShuttleId = null`。
   - `HoistTransferStage` 增加 `SourceWaitingCoord`、`TargetExitCoord`、`IsLoaded`，`HoistTransferSubState` 升级为 `ApproachingAndCallingLift`、`EnteringHoist`、`WaitingLiftAcquire`、`MovingLift`、`ExitingHoist`。
   - `ShuttleExitHoistStage` 改为 `ExitCoord`（非 `HoistAccess` 外侧格）。
6. `TransferTaskOrchestrator.cs`：
   - `BuildShuttleReachStages` 跨层时直接添加 `HoistTransferStage(..., SourceWaitingCoord, TargetAccess, TargetExitCoord, isLoaded)`（不再在前面串联阻塞式 `ShuttleMoveStage(SourceAccess)`！），并在其后添加 `if (hoist.TargetExitCoord != to) stages.Add(new ShuttleMoveStage(shuttleId, to, isLoaded))`。
   - `BuildStagesForRecovery` 在 `state.InHoist` 时选用目标层外侧非 `HoistAccess` 格构造 `ShuttleExitHoistStage`。
7. `WcsEngine.cs`：
   - 全部事件处理器（`HandleTaskAcceptedAsync`、`HandleTaskCompletedAsync`、`HandleTaskFailedAsync`、`HandleDeviceDisconnectedAsync`、`CheckInFlightTimeoutsAsync`、`FailStepAndTaskAsync`、`TimeoutStepAndFailTaskAsync`）支持 `ctx.InFlightSteps` 多在途步骤（任务失败时标记所有关联在途 `TaskStep` 失败并清理）。
   - `AdvanceTaskAsync` 允许当 `ctx.CurrentStage is HoistTransferStage` 且 `ctx.HoistSubState == ApproachingAndCallingLift` 时持续尝试推进未在途的另一侧设备（穿梭车与提升机真正并行推进）。
   - `ProcessHoistTransferStageAsync` 实现异步 5 态推进 + 超时重选备用提升机 + 目标出梯格动态避让备选邻格。
   - `LiftMoveStage` 分支统一接入 `HoistTaskPolicy.CanDispatchLiftMove(lift.Kind, ...)`。
   - `HandleStatusReportedAsync`：保护 `ApproachingAndCallingLift` / `EnteringHoist` / `WaitingLiftAcquire` / `MovingLift` / `ExitingHoist` 期间的目标外侧出梯格窗口不被误清。

- [ ] **Step 4: 运行全量 WCS 单元测试与真实 TCP E2E 测试验证并提交**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj }
```
Expected: 全部 WCS 单元 + 真实 TCP E2E + WebApi 测试全绿通过，0 失败。

Commit:
```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/ WcsDemoSolution/tests/WcsDemo.Wcs.Tests/; if ($LASTEXITCODE -eq 0) { git commit -m "feat(wcs): implement outside-hoist safety, 3 lift task kinds with async dispatch, and same-layer hoist exclusion" }
```

---

## 阶段 10.4：人工介入恢复与收尾同步（问题 1）

> **权限与安全红线（严格对齐用户需求）：**
> - 设备管理「恢复默认」、监控大屏「修改选中库位信息及状态」、监控大屏「修改输送线站台状态」三项能力**仅对 `Admin` 与 `Operator` 开放**：
>   - 后端统一标注 `[Authorize(Policy = AuthPolicies.OperatorOrAbove)]`（`Viewer` 返回 `403 Forbidden`，未登录返回 `401 Unauthorized`）；
>   - 前端统一使用 `v-if="isOperatorOrAbove"`（来自 `useAuth()`），`Viewer` 角色不显示任何编辑/复位入口。
> - 全部人工介入操作必须写入 `OperationLogs` 审计表（记录操作人、操作类型与修改前后关键状态），防止误操作不可追溯。

### Task 8: 协议与模拟器扩展（`ResetDevice` 与 `SetConveyorState`）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/MessageType.cs:4-30`
- Modify: `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/Messages/SystemMessages.cs:4-15`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ISimulatedDevice.cs:7-26`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulatedDeviceBase.cs:11-180`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs:8-260`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/LiftSimulator.cs:8-65`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs:8-115`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs:7-135`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Networking/ClientSession.cs:100-185`
- Test: `WcsDemoSolution/tests/WcsDemo.Contracts.Tests/ProtocolSerializationTests.cs`（或对应契约测试文件）
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/DeviceResetAndConveyorOverrideTests.cs`

**Interfaces:**
- Consumes: `Envelope`, `DeviceState`, `DeviceStatus`, `SimulationWorld.UnbindByHoist`（Task 5）
- Produces:
  - `MessageType.ResetDevice` + `ResetDevicePayload()`
  - `MessageType.SetConveyorState` + `SetConveyorStatePayload(DeviceState State, bool IsLoaded)`
  - `ISimulatedDevice.ResetToDefault(): void`
  - `ConveyorSimulator.SetPlatformState(DeviceState state, bool isLoaded): void`（仅允许 `DeviceState.Idle` 或 `DeviceState.Fault`，清空进行中步骤并同步更新 `State` 与 `IsLoaded`）
  - `ShuttleSimulator.ForceDetachFromHoist(Position fallbackPosition)`: 当所在提升机复位时由 `SimulationWorld.UnbindByHoist(hoistId)` 触发，安全解除 `InHoist`/`HoistId` 绑定、将穿梭车置回安全外侧格（或初始位置）并置脏标志，使下一次 `Tick` 经该穿梭车专属 TCP 端口自动推送 `StatusReport`（严格保持一机一端口隔离！）

- [ ] **Step 1: 编写协议序列化与模拟器复位/输送线覆盖失败单测（RED）**

1. `WcsDemo.Contracts.Tests` 新增：`ResetDevicePayload` 与 `SetConveyorStatePayload` 的 `ProtocolJson` 序列化/反序列化往返测试（验证枚举按 PascalCase 字符串序列化，拒绝整数）。
2. 新建 `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/DeviceResetAndConveyorOverrideTests.cs`：
   - `Shuttle_ResetToDefault_RestoresInitialPositionBatteryClearsLoadFaultAndHoistBinding`：穿梭车移动、载货、低电量、进轿厢或 `Fault` 后调用 `ResetToDefault()`，全部恢复至布局初始坐标、初始电量、`Idle`、`IsLoaded=false`、`InHoist=false`、`HoistId=null`、`ChargingState=NotCharging`，且 `SimulationWorld` 已解绑。
   - `Lift_ResetToDefault_RestoresInitialLayerClearsCargoAndDetachesBoundShuttle`：提升机在 L2 且轿厢内载有穿梭车（或 `HasCargo = true`）并处于 `Fault`/`Busy` 时调用 `ResetToDefault()`，提升机回到初始层 `Idle`、`HasCargo = false`，原轿厢内穿梭车被安全解绑且在下次 `Tick` 产生 `DeviceStatusChangedEvent`。
   - `Conveyor_ResetToDefault_AndSetPlatformState_UpdatesStateAndIsLoaded`：输送线在 `Busy`/`Fault`/`IsLoaded=true` 下 `ResetToDefault()` 回到 `Idle + IsLoaded=false`；`SetPlatformState(DeviceState.Fault, true)` 生效；传入非法状态 `DeviceState.Busy` 或 `Charging` 抛出异常。
   - `TcpSession_HandlesResetDeviceAndSetConveyorState_AndPushesStatusReport`：经真实 TCP `DeviceTcpServer` 发送 `ResetDevice` / `SetConveyorState`，收到对应端口回推的最新 `StatusReport`。

- [ ] **Step 2: 运行 Contracts 与 DeviceSimulator 测试确认失败**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Contracts.Tests/WcsDemo.Contracts.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj --filter "FullyQualifiedName~DeviceResetAndConveyorOverrideTests" }
```
Expected: FAIL（新消息类型与方法尚未定义）。

- [ ] **Step 3: 实现 Contracts 协议与 DeviceSimulator 处理逻辑**

1. `MessageType.cs` 追加 `ResetDevice`、`SetConveyorState`；`SystemMessages.cs` 追加 `ResetDevicePayload()` 与 `SetConveyorStatePayload(DeviceState State, bool IsLoaded)`。
2. `SimulatedDeviceBase.cs`：保存 `protected Position InitialPosition { get; }`；实现 `public virtual void ResetToDefault()` 锁内清空 `_activeStepId`/`_remaining`/`_willFail`/`_failureCode`/`_pendingTarget`/`_pendingBatteryCost`、重置 `State = DeviceState.Idle`、`CurrentPosition = InitialPosition`。
3. `ShuttleSimulator.cs`：保存 `private readonly double _initialBattery;`、`private bool _dirtyStatus;`；重写 `ResetToDefault()` 恢复初始电量与空车状态并解绑 `_world?.Unbind(this)`；新增 `ForceDetachFromHoist()` 解除 `InHoist`/`HoistId`/`_pendingHoistId` 并将车位恢复至所在层外侧安全邻格（回退 `InitialPosition`）且置 `_dirtyStatus = true`（在 `OnTick` 消费并推送 `DeviceStatusChangedEvent`）。
4. `LiftSimulator.cs`：重写 `ResetToDefault()` 置 `_hasCargo = false` 并调用 `_world?.UnbindByHoist(DeviceId)`。
5. `ConveyorSimulator.cs`：重写 `ResetToDefault()` 清空 `_isLoaded`/`_pendingLoadState`/`_dirtyStatus`；新增 `SetPlatformState(DeviceState state, bool isLoaded)` 仅接受 `Idle`/`Fault`。
6. `ClientSession.cs`：`HandleIncoming` 新增 `MessageType.ResetDevice` 与 `MessageType.SetConveyorState`（校验设备为 `ConveyorSimulator`，非法设备类型或非法状态回推失败/忽略并记录日志），执行后立即向当前会话推送最新 `StatusReport`。

- [ ] **Step 4: 运行 Contracts 与 DeviceSimulator 全量测试验证通过并提交**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Contracts.Tests/WcsDemo.Contracts.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj }
```
Expected: 全部通过。

Commit:
```powershell
git add WcsDemoSolution/src/WcsDemo.Contracts/ WcsDemoSolution/src/WcsDemo.DeviceSimulator/ WcsDemoSolution/tests/WcsDemo.Contracts.Tests/ WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/; if ($LASTEXITCODE -eq 0) { git commit -m "feat(contracts,simulator): add ResetDevice and SetConveyorState protocol and simulator handlers" }
```

---

### Task 9: 后端人工介入恢复闭环（Domain + WMS 库位手动编辑 + WCS 设备复位/输送线覆盖 + WebApi 权限接口）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wms/Location.cs:6-95`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wms/Container.cs:6-110`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wms/InventoryTransactionType.cs:4-12`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/LocationService.cs:11-110`（含其请求 DTO 与 `ILocationService` 接口）
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Drivers/IDeviceClientManager.cs:10-40`、`DeviceClientManager.cs:11-135`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/IWcsEngineControl.cs:15-30`、`IWcsControlService.cs:35-65`、`WcsControlService.cs:16-235`、`WcsEngine.cs:40-165,1965-2100`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/DevicesController.cs:10-85`、`LocationsController.cs:12-85`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/ItemLocationInventoryServiceTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsAndSignalRApiTests.cs`

**Interfaces:**
- Consumes: Task 3 (`SpaceReservationManager.ReleaseHoistAll`), Task 8 (`MessageType.ResetDevice`, `MessageType.SetConveyorState`)
- Produces:
  - Domain：
    - `Location.SetStatusManually(LocationStatus status)`
    - `Container.UpdateInfoManually(string barcode, long itemId, int quantity)` 与 `Container.ClearFromLocationManually()`（置 `Status = ContainerStatus.Outbound, LocationId = null`，保留 `InventoryTransactions` 历史关联）
    - `InventoryTransactionType.ManualAdjust`
  - WMS：
    - `UpdateLocationManualRequest(LocationStatus Status, bool HasContainer, string? ContainerBarcode, long? ItemId, int? Quantity, string? Remark)`
    - `ILocationService.UpdateManuallyAsync(long id, UpdateLocationManualRequest request, string? operatorName, CancellationToken ct)`
  - WCS：
    - `IDeviceClientManager.SendResetDeviceAsync(string deviceId, CancellationToken ct)`、`SendSetConveyorStateAsync(string deviceId, DeviceState state, bool isLoaded, CancellationToken ct)`
    - `IWcsEngineControl.ResetDeviceAsync(string deviceId, CancellationToken ct)`、`UpdateConveyorStateAsync(string deviceId, DeviceRunState state, bool isLoaded, CancellationToken ct)`（走 `WcsEngine` 单循环命令队列，零并发竞态！）
    - `IWcsControlService.ResetDeviceAsync(string deviceId, string? operatorName, CancellationToken ct)`、`UpdateConveyorStateAsync(string deviceId, DeviceRunState state, bool isLoaded, string? operatorName, CancellationToken ct)`
  - WebApi（全部严格 `[Authorize(Policy = AuthPolicies.OperatorOrAbove)]`）：
    - `POST /api/v1/devices/{deviceId}/reset` → 恢复单台设备为布局默认状态
    - `PUT /api/v1/devices/{deviceId}/conveyor-state` → 修改输送线站台状态（`{ state: "Idle" | "Fault", isLoaded: boolean }`）
    - `PUT /api/v1/locations/{id:long}` → 修改库位信息（容器条码/物料/数量）与状态，成功后调用 `engineControl.NotifyWakeup("LocationManualUpdated")`

- [ ] **Step 1: 编写 WMS、WCS 与 WebApi 权限失败测试（RED）**

1. `ItemLocationInventoryServiceTests.cs` 新增：
   - `UpdateManuallyAsync_FreeToOccupied_CreatesContainerAndLogsAuditAndTransaction`：空闲库位手动改为 `Occupied` 并填写条码/物料/数量后，库位状态更新、新容器落库、写入 `ManualAdjust` 流水与 `OperationLog`。
   - `UpdateManuallyAsync_OccupiedToFree_ClearsContainerAndUpdatesStatus`：有货库位手动改为 `Free`，原容器执行 `ClearFromLocationManually()`（`Status = Outbound, LocationId = null`），库位变 `Free`。
   - `UpdateManuallyAsync_OccupiedEditContainerInfo_UpdatesBarcodeItemAndQuantity`：就地修改容器条码/SKU/数量并校验条码唯一性（与其他容器重复抛 `DomainException`）。
   - `UpdateManuallyAsync_RejectsWhenActiveTaskOrStagedContainerReferencesLocation`：存在 `Executing`/`Queued`/`WaitingPickup` 任务或 `Staged` 容器引用该库位时抛 `InvalidOperationException`（409）；任务为 `Failed`/`Completed` 时允许人工恢复修改。
2. `WcsEngineTests.cs` 新增：
   - `ResetDeviceAsync_AbortsActiveStuckTask_ReleasesReservations_SendsResetAndRestoresDefault`：穿梭车/提升机在任务卡住或故障状态下调用 `ResetDeviceAsync`，验证活跃任务被中止标记 `Failed(DEVICE_RESET)`、预约清空并重新登记初始物理格、发送 `ResetDevice` 指令、刷新快照与 SignalR 推送。
   - `ResetDeviceAsync_ConveyorWithWaitingPickup_IsRejectedWithConflict`：存在 `WaitingPickup` 出库任务时拒绝复位并提示先确认搬离。
   - `UpdateConveyorStateAsync_UpdatesSimulatorAndStateStore_AndRejectsNonConveyor`：修改输送线 `State`/`IsLoaded` 同步下发模拟器与更新内存状态；对非输送线设备或存在 `WaitingPickup` 时置 `IsLoaded = false` 返回冲突/校验错误。
3. `WcsAndSignalRApiTests.cs` 新增权限与端到端 API 测试：
   - `Viewer` 调用 `POST /api/v1/devices/{id}/reset`、`PUT /api/v1/devices/{id}/conveyor-state`、`PUT /api/v1/locations/{id}` **全部返回 `403 Forbidden`**；
   - `Operator` 与 `Admin` 调用上述三个接口均返回 `200 OK` 并写入 `OperationLogs` 审计记录。

- [ ] **Step 2: 运行新增测试确认失败**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter "FullyQualifiedName~UpdateManuallyAsync"; dotnet test WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --filter "FullyQualifiedName~WcsAndSignalRApiTests"
```
Expected: FAIL（新接口与方法尚未实现）。

- [ ] **Step 3: 实现 Domain、WMS、WCS 与 WebApi 后端逻辑**

1. **Domain**：
   - `Location.cs` 新增 `public void SetStatusManually(LocationStatus status) => Status = status;`。
   - `Container.cs` 新增 `UpdateInfoManually(string barcode, long itemId, int quantity)`（校验非空条码、长度 ≤ 64、`quantity > 0`）与 `ClearFromLocationManually()`（置 `Status = ContainerStatus.Outbound; LocationId = null; StagingBufferId = null; OriginalLocationId = null; StagedByTaskId = null;`）。
   - `InventoryTransactionType.cs` 追加 `ManualAdjust`。
2. **WMS (`LocationService.cs`)**：
   - 在 `IUnitOfWork.ExecuteInTransactionAsync` 内执行 `UpdateManuallyAsync`：
     - 查库位（不存在抛 `KeyNotFoundException`）。
     - 校验活跃任务防护：查询 `ITransferTaskRepository` 中 `Status is Queued or Executing or WaitingPickup` 且 `SourceCode == loc.Code || TargetCode == loc.Code` 的任务；查询 `IContainerRepository` 中 `Status == Staged && OriginalLocationId == loc.Id` 的暂存容器；命中即抛 `InvalidOperationException("该库位存在进行中任务或暂存关联，请先处理对应任务后再手动修改")`。
     - 校验状态与容器一致性：
       - 若 `request.Status is LocationStatus.Free or LocationStatus.Disabled or LocationStatus.Locked`：若 `request.HasContainer` 为 `true` 抛 `DomainException("空闲/锁定/禁用库位不能绑定在库容器")`；若库位当前存在在库容器，调用 `existing.ClearFromLocationManually()` 并写一条 `ManualAdjust` 负数流水。
       - 若 `request.Status is LocationStatus.Occupied or LocationStatus.Reserved`：必须 `request.HasContainer == true` 且提供合法 `ContainerBarcode`、`ItemId`（在 `IItemRepository` 存在）、`Quantity > 0`；校验条码未与其他容器冲突；存在则 `UpdateInfoManually`，不存在则 `new Container(...)` 入库，变更时写 `ManualAdjust` 流水。
     - 调用 `loc.SetStatusManually(request.Status)`，写入 `OperationLog("Location", ...)`。
3. **WCS (`DeviceClientManager` + `WcsEngine` + `WcsControlService`)**：
   - `DeviceClientManager` 实现 `SendResetDeviceAsync` 与 `SendSetConveyorStateAsync`。
   - `WcsEngine` 新增 `_resetDeviceQueue` 与 `_conveyorStateQueue`（与 `_confirmPickupQueue` 同构的单循环 `ConcurrentQueue` + `TaskCompletionSource` 模式），在主循环 `ProcessManualCommandsAsync` 中安全执行：
     - `ResetDeviceAsync`：查找布局中 `DeviceInstance` 默认定义；若为 `Conveyor` 且数据库存在该输送线的 `WaitingPickup` 任务抛 `InvalidOperationException`；中止并失败 `_activeTasks` 中关联该设备的全部活跃任务（`FailStepAndTaskAsync(ctx, "DEVICE_RESET", ...)`）；按设备类型彻底清理预约（Shuttle：`ReleaseAllForDevice` + `ReleaseChargingStationsForDevice` + `RegisterPhysicalCell(initialCoord)`；Lift：`ReleaseHoistAll(deviceId)` 并清理原轿厢内穿梭车 `HoistCabin` 绑定；Conveyor：`ReleaseConveyorPort(deviceId)`）；向模拟器发送 `ResetDevice`（若已连接），同步更新 `_stateStore`、立刻刷库 `FlushDirtySnapshotsCoreAsync` 并经 SignalR 广播 `DeviceStatusChanged`。
     - `UpdateConveyorStateAsync`：校验设备为 `Conveyor`、`state is DeviceRunState.Idle or DeviceRunState.Fault`；若存在运行中 `ConveyorTransferStage` 或存在 `WaitingPickup` 任务且企图置 `isLoaded = false` 抛 `InvalidOperationException`；向模拟器发送 `SetConveyorState`（若已连接），同步更新 `_stateStore`、刷库并广播 `DeviceStatusChanged`、唤醒主循环。
   - `WcsControlService` 封装上述两个方法（兼容 `Wcs:Enabled == false` 时的快照回退路径），写入 `OperationLog("DeviceControl", ..., operatorName)`。
4. **WebApi (`DevicesController` & `LocationsController`)**：
   - `DevicesController` 新增 `POST {deviceId}/reset` 与 `PUT {deviceId}/conveyor-state`，均加 `[Authorize(Policy = AuthPolicies.OperatorOrAbove)]`。
   - `LocationsController` 新增 `PUT {id:long}`，加 `[Authorize(Policy = AuthPolicies.OperatorOrAbove)]`，调用 `locationService.UpdateManuallyAsync(...)` 后调用 `engineControl.NotifyWakeup("LocationManualUpdated")`。

- [ ] **Step 4: 运行全量后端测试验证通过并提交**

Run（`BypassSandbox: true`）:
```powershell
dotnet test WcsDemoSolution/WcsDemoSolution.slnx --filter "FullyQualifiedName!~MySqlIntegrationTests"
```
Expected: 全部离线后端测试（556 + 新增用例）全部通过，0 失败。

Commit:
```powershell
git add WcsDemoSolution/src/WcsDemo.Domain/ WcsDemoSolution/src/WcsDemo.Wms/ WcsDemoSolution/src/WcsDemo.Wcs/ WcsDemoSolution/src/WcsDemoWebApi/ WcsDemoSolution/tests/; if ($LASTEXITCODE -eq 0) { git commit -m "feat(api,wms,wcs): add OperatorOrAbove device reset, conveyor state override, and manual location recovery" }
```

---

### Task 10: 前端设备恢复默认与监控大屏人工恢复 UI + 全量验证与文档收尾

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/api/devices.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/api/locations.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/stores/devices.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/DevicesView.vue:195-330`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue:1-160,235-360,550-660`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/DevicesView.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LiveMonitorView.spec.ts`
- Docs（合并收尾同步）: `WcsDemoSolution/docs/progress.md`、`CLAUDE.md`、`WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`

**Interfaces:**
- Consumes: Task 9 后端 3 个 `OperatorOrAbove` 接口 + 既有 `listItemsApi()`（`src/api/items.ts`）
- Produces:
  - `resetDeviceApi(deviceId: string): Promise<string>`、`updateConveyorStateApi(deviceId: string, payload: { state: 'Idle' | 'Fault'; isLoaded: boolean }): Promise<string>`
  - `updateLocationManualApi(id: number, payload: UpdateLocationManualRequest): Promise<LocationDto>`
  - `useDeviceStore().resetDevice(deviceId)`、`updateConveyorState(deviceId, payload)`
  - `DevicesView.vue`：每台设备卡片（穿梭车/提升机/输送线）在 `v-if="isOperatorOrAbove"` 下显示 `恢复默认` 按钮（`data-testid="reset-device-${dev.deviceId}"`），弹窗二次确认后执行复位并刷新列表与预约
  - `LiveMonitorView.vue`：
    - 统一解析选中输送线（既支持点击输送线图标触发 `selectedDevice?.kind === 'Conveyor'`，也支持点击输送线格边缘触发 `selectedCell` 命中该格绑定输送线）
    - 选中库位且 `isOperatorOrAbove`：展示 `修改库位` 按钮（`data-testid="edit-location-btn"`），打开弹窗编辑库位状态（`Free`/`Occupied`/`Locked`/`Reserved`/`Disabled`）、容器条码、物料下拉（懒加载 `listItemsApi()`）、数量与备注；按状态联动显隐/校验容器字段
    - 选中输送线且 `isOperatorOrAbove`：展示 `修改站台状态` 按钮（`data-testid="edit-conveyor-btn"`），打开弹窗编辑运行状态（`Idle`/`Fault`）与站台载货（`站台有货`/`空闲无货`）；提交后刷新快照与设备状态

- [ ] **Step 1: 在 `DevicesView.spec.ts` 与 `LiveMonitorView.spec.ts` 编写失败单测（RED）**

1. `DevicesView.spec.ts` 新增：
   - `Operator` / `Admin` 角色下，穿梭车、提升机、输送线卡片均展示 `恢复默认` 按钮；点击确认后调用 `resetDeviceApi(deviceId)` 并弹出成功提示。
   - `Viewer` 角色下，不渲染任何 `恢复默认` 按钮。
2. `LiveMonitorView.spec.ts` 新增：
   - `Operator` / `Admin` 选中库位后展示 `修改库位` 按钮，打开弹窗修改状态与容器信息并提交 `updateLocationManualApi`，触发快照刷新。
   - `Operator` / `Admin` 选中输送线设备（或点击输送线格 `select-cell`）后展示 `修改站台状态` 按钮，打开弹窗修改 `state` / `isLoaded` 并提交 `updateConveyorStateApi`。
   - `Viewer` 角色选中库位或输送线时，均**不渲染** `修改库位` 与 `修改站台状态` 按钮。

- [ ] **Step 2: 运行前端视图测试确认失败**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web; npm run test:run -- src/views/__tests__/DevicesView.spec.ts src/views/__tests__/LiveMonitorView.spec.ts
```
Expected: FAIL（按钮与弹窗逻辑尚未实现）。

- [ ] **Step 3: 实现前端 API、Store 与页面交互**

1. `src/api/devices.ts` & `src/stores/devices.ts`：新增 `resetDeviceApi`、`updateConveyorStateApi` 及对应 store actions（调用后刷新 `loadDevices()` 与 `loadReservations()`）。
2. `src/types/wms.ts` & `src/api/locations.ts`：新增 `UpdateLocationManualRequest` 与 `updateLocationManualApi`。
3. `DevicesView.vue`：在三类设备卡片操作区添加 `v-if="isOperatorOrAbove"` 的 `恢复默认` 按钮，使用 `ElMessageBox.confirm('恢复默认将重置设备至布局初始位置与空闲无货状态，并中止该设备当前运行中任务，是否继续？', '恢复默认状态', { type: 'warning' })` 二次确认。
4. `LiveMonitorView.vue`：
   - 新增 `selectedConveyorDevice` 计算属性：优先取 `selectedDevice.value?.kind === 'Conveyor' ? selectedDevice.value : null`，否则当 `selectedCell.value` 命中 `layout.value.devices` 中对应坐标的 `Conveyor` 时，从 `deviceStore.devices` 解析该输送线设备。
   - 新增库位手动编辑弹窗（`ElDialog`）：状态切为 `Occupied`/`Reserved` 时自动显示并校验容器条码/SKU 下拉/数量 > 0；切为 `Free`/`Locked`/`Disabled` 时自动隐藏并清空容器提交字段，提示“将清理该库位当前在库容器关联”。
   - 新增输送线站台状态编辑弹窗（`ElDialog`）：提供 `运行状态`（`空闲 Idle` / `故障 Fault`）与 `站台货物`（`空闲无货` / `站台有货`）单选切换；若当前存在 `WaitingPickup` 任务，弹窗内明确提示“存在待搬离出库任务，如需清货闭环请点击「确认已搬离」”。

- [ ] **Step 4: 全量回归验证（前端 + 后端 + 文档收尾）并提交**

Run（前端全量检查）:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run test:run }; if ($LASTEXITCODE -eq 0) { npm run build }
```
Run（后端全量构建与离线测试，`BypassSandbox: true`）:
```powershell
dotnet build WcsDemoSolution/WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/WcsDemoSolution.slnx --filter "FullyQualifiedName!~MySqlIntegrationTests" }
```
Expected: 后端 0 警告 0 错误、全部离线用例全绿；前端 `typecheck` / `lint` / `test:run` / `build` 全部 0 错误通过。

同步更新 `WcsDemoSolution/docs/progress.md`、`CLAUDE.md` 与 `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md` 的阶段 10 交付摘要与关键裁决后提交收尾 commit。
