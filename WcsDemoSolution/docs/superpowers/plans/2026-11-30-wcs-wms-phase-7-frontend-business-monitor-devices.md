# 阶段 7：前端业务页面 + 监控大屏 + 设备管理实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在 `WcsDemoSolution/src/WcsDemo.Web` 补齐设计文档 8.1–8.4 定义的全部 11 个前端业务、作业、监控与系统管理页面（仪表盘 + ECharts、实时监控大屏、入库单、出库单、移库单、库存/库位/物料查询维护、任务中心与清障/恢复时间线、设备管理与充电/仿真参数配置弹窗、用户管理、角色权限、操作日志），并将全量路由从阶段 6 占位页切换为完整可交互实现。

**Architecture:**
- 严格遵循设计文档 8.2 目录约定：`src/types`（WMS / WCS / System 强类型 DTO）、`src/api`（按业务模块拆分的 REST 客户端）、`src/stores`（新增 `useDeviceStore` 统一承接设备实时状态、空间预约快照与 SignalR 告警流）、`src/utils`（统一时间/坐标/枚举标签格式化与预约资源键解析）、`src/components`（扩展 `warehouse-canvas` 监控渲染与动画、新增 `common/EChartPanel.vue`、`devices/*Dialog.vue`、`tasks/TaskDetailDrawer.vue`）、`src/views`（11 个真实业务视图）。
- 严格对齐 `WcsDemoWebApi` 现有 REST 与 SignalR 契约，**本阶段零后端改动**（保持后端 443 个测试零回归）：
  - 正常响应 `{ success, data, message }` 经 `unwrapData` 解包；对于 `POST /api/v1/devices/{id}/clear-fault` 与 `query-status` 这类返回 `ApiResponse<object?>.Ok(null, message)` 的无数据接口，在 `src/api/http.ts` 新增 `unwrapVoid` 校验 `success === true` 并返回提示文案，避免 `unwrapData` 误判 `data === null` 为异常。
  - 所有枚举参数与字段严格使用后端 PascalCase 字符串，严禁传整数。
  - 全部操作按钮遵循后端 RBAC 策略：`Viewer` 只读浏览、`Operator` 可操作单据/物料/库位/任务重发/清故障与查询状态、`Admin` 可发布/回滚布局、修改充电/仿真参数与管理用户/角色。
- 一并偿还 `progress.md` 记录的阶段 6 延后优化项：`useRealtime` 登出断开单例连接与 `connect()`/`disconnect()` 竞态防护及重连单测；`WarehouseCanvas.vue` 监听动态 `mode` 与 `handleDrop` 设备类型白名单；`renderer.ts` `renderGrid` 层防御过滤。

**Tech Stack:** Node.js `18.15.0` / npm `9.5.0`、Vue `3.5`、Vite `5.4`、TypeScript `5.6`、Element Plus `2.8`、`@element-plus/icons-vue` `2.3`、Pinia `2.2`、Vue Router `4.4`、Axios `1.7`、Konva `9.3`、**ECharts `5.5`**、`@microsoft/signalr` `8.0`、Vitest `2.1`、`@vue/test-utils` `2.4`、jsdom `25.0`、ESLint `8.57`。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（重点 2、4、5.4–5.8、7.1–7.5、8.1–8.4、9、10、11）

## Global Constraints

- 前端工程根目录固定为 `WcsDemoSolution/src/WcsDemo.Web`；本阶段**不修改任何 `.NET` 后端代码与数据库迁移**，确保后端既有 443 个测试零回归。
- 本机运行环境为 **Node.js `v18.15.0` + npm `9.5.0`**（未安装 `pnpm`）：
  - 统一使用 `npm` 管理依赖与脚本；新增依赖 `echarts@^5.5.1`（兼容 Node 18）。
  - Windows 沙箱下若 `npm install` 因无网络或 `EPERM: mkdir` 失败，按沙箱规则使用 `BypassSandbox: true` 安装；`npm run typecheck` / `npm run lint` / `npm run test:run` / `npm run build` 优先在沙箱内执行。
- PowerShell 5.1 语法约束：**严禁使用 `&&`**，串联命令使用 `; if ($LASTEXITCODE -eq 0) { ... }`。
- 后端 API 契约约束：
  - 所有 REST 接口前缀 `/api/v1/...`（`httpClient` 已配置 `baseURL: '/api'`，请求路径均以 `/v1/...` 开头）。
  - 枚举字段必须使用 PascalCase 字符串，严禁整数：
    - `InboundOrderStatus`: `'Created' | 'Receiving' | 'Completed' | 'Cancelled'`
    - `OutboundOrderStatus`: `'Created' | 'Allocated' | 'Picking' | 'Completed' | 'Cancelled'`
    - `MoveOrderStatus`: `'Created' | 'Executing' | 'Completed' | 'Failed' | 'Cancelled'`
    - `LocationStatus`: `'Free' | 'Occupied' | 'Locked' | 'Reserved' | 'Disabled'`
    - `ContainerStatus`: `'InStock' | 'Staged' | 'InTransit' | 'Outbound'`
    - `InventoryTransactionType`: `'Inbound' | 'Outbound' | 'Move' | 'Clearance' | 'Restore'`
    - `TransferTaskType`: `'Inbound' | 'Outbound' | 'Move' | 'Clearance' | 'Restore' | 'Charge' | 'LeaveCharger'`
    - `TransferTaskStatus`: `'Queued' | 'Executing' | 'Completed' | 'Failed'`
    - `TaskStepStatus`: `'Pending' | 'Dispatching' | 'Accepted' | 'Running' | 'Completed' | 'Failed' | 'TimedOut'`
    - `TaskEventType`: `'ReservationWait' | 'Reroute' | 'Clearance' | 'Restore' | 'Fault'`
    - `DeviceRunState`: `'Idle' | 'Busy' | 'Charging' | 'Fault' | 'Offline'`
    - `DeviceChargingState`: `'NotCharging' | 'Charging' | 'FullyCharged'`
    - `ChargingPriority`: `'Low' | 'Normal' | 'High'`
    - `ReservationResourceType`: `'Cell' | 'ChargingStation' | 'Buffer' | 'HoistAccess' | 'HoistCabin' | 'HoistShaft'`
    - `ReservationKind`: `'Physical' | 'Window' | 'Exclusive'`
  - SignalR 端点 `/hubs/monitor` 8 类强类型事件名：`DeviceStatusChanged`、`TaskProgress`、`TaskCompleted`、`TaskFailed`、`LayoutPublished`、`TaskWaiting`、`TaskRerouted`、`RelocationCreated`。
  - 仓库未发布布局时 `GET /api/v1/layouts/current` 返回 404，监控大屏与仪表盘必须优雅展示「尚未发布布局，前往建模器发布」引导，禁止抛出未捕获异常。
- 文档、界面文案、代码注释与 Git 提交信息统一使用中文；日期格式 `YYYY年MM月DD日`。

---

## 本阶段范围与关键裁决

### 纳入范围
1. **契约与 API 层补全**：新增 `wms.ts` / `wcs.ts` / `system.ts` 类型定义与 8 个模块化 API 文件；`http.ts` 新增 `unwrapVoid` 适配无 data 响应；`formatters.ts` 统一枚举中文标签、坐标格式与预约资源键解析。
2. **实时连接加固与设备状态仓库**：修复 `useRealtime` 登出残留与并发连接竞态；新增 `useDeviceStore` 集中管理设备快照、预约列表与实时告警流，供监控大屏、设备管理页与仪表盘共享。
3. **2D 画布监控模式增强**：在阶段 6 `WarehouseCanvas` 基础上补齐监控叠加细节（平滑坐标过渡、提升机轿厢当前层徽标、充电桩/缓冲位占用态、低电量/等待超时告警光圈、预约调试层含 `Exclusive`）以及阶段 6 延后的 3 项防御修复。
4. **全部 11 个业务/监控/作业/系统视图**：
   - 概览：`DashboardView`（KPI + ECharts 三图 + 最近动态）
   - 仓库：`LiveMonitorView`（复用 2D 画布 + 楼层/轿厢切换 + 预约开关 + 实时事件流）
   - 业务：`InboundOrdersView`、`OutboundOrdersView`、`MoveOrdersView`、`InventoryView`（含容器/流水/库位启禁用与物料维护）
   - 作业：`TasksView` + `TaskDetailDrawer`（含清障/恢复聚合时间线与失败重发）、`DevicesView` + `ChargingPolicyDialog` + `SimulationSettingsDialog`
   - 系统：`UsersView`、`RolesView`、`OperationLogsView`
5. **路由与导航收口**：移除 `PlaceholderView` 与侧边栏 `P7` 徽标，将 `DEFAULT_HOME_PATH` 切换为 `/dashboard`，同步更新既有守卫与登录单测。

### 明确延后项（留待阶段 8）
- Vite 生产构建 `manualChunks` 拆包优化（消除单 chunk > 500 kB 告警）。
- Docker Compose、Nginx 反代配置、GitHub Actions CI、MySQL 真实集成测试与 README 演示素材。

---

## 文件结构

**修改（`WcsDemoSolution/src/WcsDemo.Web/`）**
- `package.json`（新增 `echarts@^5.5.1`）
- `src/api/http.ts`（新增 `unwrapVoid`）
- `src/composables/useRealtime.ts`（竞态防护 + `disconnectRealtime`）
- `src/composables/useAuth.ts`、`src/main.ts`（登出 / 401 时断开 SignalR 单例）
- `src/components/warehouse-canvas/types.ts`、`renderer.ts`、`WarehouseCanvas.vue`（监控增强 + 阶段 6 防御修复）
- `src/router/guards.ts`、`src/router/index.ts`、`src/components/layout/AppShell.vue`、`src/views/ForbiddenView.vue`（接入全量真实视图、默认首页切换 `/dashboard`）
- 删除：`src/views/PlaceholderView.vue`

**新增（`WcsDemoSolution/src/WcsDemo.Web/`）**
- 类型：`src/types/wms.ts`、`src/types/wcs.ts`、`src/types/system.ts`
- 工具：`src/utils/formatters.ts`
- API：`src/api/items.ts`、`src/api/locations.ts`、`src/api/inventory.ts`、`src/api/orders.ts`、`src/api/devices.ts`、`src/api/tasks.ts`、`src/api/settings.ts`、`src/api/system.ts`
- 状态：`src/stores/devices.ts`
- 组件：
  - `src/components/common/EChartPanel.vue`
  - `src/components/devices/ChargingPolicyDialog.vue`
  - `src/components/devices/SimulationSettingsDialog.vue`
  - `src/components/tasks/TaskDetailDrawer.vue`
- 视图：
  - `src/views/DashboardView.vue`
  - `src/views/LiveMonitorView.vue`
  - `src/views/InboundOrdersView.vue`
  - `src/views/OutboundOrdersView.vue`
  - `src/views/MoveOrdersView.vue`
  - `src/views/InventoryView.vue`
  - `src/views/TasksView.vue`
  - `src/views/DevicesView.vue`
  - `src/views/UsersView.vue`
  - `src/views/RolesView.vue`
  - `src/views/OperationLogsView.vue`
- 自动化测试（新增/扩展）：
  - `src/api/__tests__/http.spec.ts`（扩展）
  - `src/utils/__tests__/formatters.spec.ts`
  - `src/api/__tests__/businessApis.spec.ts`
  - `src/api/__tests__/wcsAndSystemApis.spec.ts`
  - `src/composables/__tests__/useRealtime.spec.ts`（扩展）
  - `src/stores/__tests__/devices.spec.ts`
  - `src/components/warehouse-canvas/__tests__/renderer.spec.ts`（扩展）
  - `src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts`（扩展）
  - `src/views/__tests__/LiveMonitorView.spec.ts`
  - `src/components/devices/__tests__/SettingsDialogs.spec.ts`
  - `src/views/__tests__/DevicesView.spec.ts`
  - `src/views/__tests__/TasksView.spec.ts`
  - `src/views/__tests__/OrdersViews.spec.ts`
  - `src/views/__tests__/InventoryView.spec.ts`
  - `src/views/__tests__/DashboardView.spec.ts`
  - `src/views/__tests__/SystemViews.spec.ts`
  - `src/router/__tests__/guards.spec.ts`（同步默认首页）、`src/views/__tests__/LoginView.spec.ts`（同步默认首页）、`src/components/layout/__tests__/AppShell.spec.ts`（断言无 `P7` 标签）

---

### Task 1: 安装 ECharts、`http.ts` 空数据解包、领域契约类型与通用格式化工具

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/package.json`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/api/http.ts:107-116`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/types/wcs.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/types/system.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/utils/formatters.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/http.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/formatters.spec.ts`

**Interfaces:**
- Consumes: `src/types/api.ts`（`ApiResponse<T>`、`ApiError`）、`src/types/layout.ts`（`DeviceKind`）、`src/types/realtime.ts`（`DeviceRunState`、`DeviceChargingState`、`TransferTaskType`、`TransferTaskStatus`、`TaskStepStatus`）
- Produces:
  - `unwrapVoid(request: Promise<AxiosResponse<ApiResponse<unknown>>>): Promise<string>`
  - `src/types/wms.ts`: `ItemDto`、`CreateItemRequest`、`UpdateItemRequest`、`LocationStatus`、`LocationDto`、`ContainerStatus`、`ContainerViewDto`、`InventoryTransactionType`、`InventoryTransactionViewDto`、`InboundOrderStatus`、`InboundOrderLineDto`、`InboundOrderDto`、`CreateOrderLineRequest`、`CreateInboundOrderRequest`、`OutboundOrderStatus`、`OutboundOrderLineDto`、`OutboundOrderDto`、`CreateOutboundOrderRequest`、`MoveOrderStatus`、`MoveOrderLineDto`、`MoveOrderDto`、`CreateMoveOrderRequest`
  - `src/types/wcs.ts`: `DeviceViewDto`、`ReservationResourceType`、`ReservationKind`、`ReservationViewDto`、`TaskEventType`、`TransferTaskDto`、`TaskStepDto`、`TaskEventDto`、`ChargingPriority`、`ChargingPolicyDto`、`UpdateChargingPolicyRequest`、`SimulationSettingDto`、`UpdateSimulationSettingRequest`
  - `src/types/system.ts`: `UserSummaryDto`、`CreateUserRequest`、`UpdateUserRequest`、`UpdateUserRolesRequest`、`ResetUserPasswordRequest`、`RoleDto`、`OperationLogDto`
  - `src/utils/formatters.ts`: `formatDateTime`、`formatCoord`、`formatDeviceLocation`、`parseReservationResourceKey`、`ParsedReservationResource`、各枚举的 `*_META` 中文标签与 Element Plus Tag 类型映射

- [ ] **Step 1: 安装 ECharts 5.5 依赖**

在 `WcsDemoSolution/src/WcsDemo.Web` 目录执行：
```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npm install echarts@^5.5.1
```
（若沙箱无网络则按规范使用 `BypassSandbox: true` 执行。）

- [ ] **Step 2: 编写 `formatters.spec.ts` 与 `http.spec.ts` 失败测试**

在 `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/http.spec.ts` 末尾追加 `unwrapVoid` 测试用例：

```ts
import { unwrapVoid } from '@/api/http'

// 在 describe 块内新增：
it('unwrapVoid 对 data 为 null 但 success 为 true 的响应返回提示消息', async () => {
  const msg = await unwrapVoid(
    Promise.resolve({
      status: 200,
      data: { success: true, data: null, message: '已向设备 SHUTTLE-01 发送清故障指令' },
    } as never),
  )
  expect(msg).toBe('已向设备 SHUTTLE-01 发送清故障指令')

  await expect(
    unwrapVoid(
      Promise.resolve({
        status: 200,
        data: { success: false, data: null, message: '执行失败' },
      } as never),
    ),
  ).rejects.toThrow('执行失败')
})
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/formatters.spec.ts`：

```ts
import { describe, it, expect } from 'vitest'
import {
  formatCoord,
  formatDateTime,
  formatDeviceLocation,
  parseReservationResourceKey,
  getTaskTypeLabel,
  getDeviceStateMeta,
} from '@/utils/formatters'

describe('formatters 通用格式化与预约资源解析', () => {
  it('formatCoord 与 formatDeviceLocation 正确格式化网格与轿厢位置', () => {
    expect(formatCoord(1, 3, 2)).toBe('R1-C03-L2')
    expect(formatCoord(null, 3, 2)).toBe('--')
    expect(
      formatDeviceLocation({
        kind: 'Shuttle',
        row: 1,
        column: 3,
        layer: 2,
        inHoist: false,
        hoistId: null,
      }),
    ).toBe('R1-C03-L2')
    expect(
      formatDeviceLocation({
        kind: 'Shuttle',
        row: 1,
        column: 2,
        layer: 2,
        inHoist: true,
        hoistId: 'LIFT-01',
      }),
    ).toBe('轿厢(LIFT-01) · L2')
    expect(
      formatDeviceLocation({
        kind: 'Lift',
        row: 2,
        column: 1,
        layer: 3,
        inHoist: false,
        hoistId: null,
      }),
    ).toBe('轿厢当前第 3 层')
  })

  it('parseReservationResourceKey 能解析 6 类空间预约资源键', () => {
    expect(parseReservationResourceKey('Cell(2,1,4)')).toEqual({
      type: 'Cell',
      layer: 2,
      row: 1,
      column: 4,
    })
    expect(parseReservationResourceKey('Buffer(1,3,2)')).toEqual({
      type: 'Buffer',
      layer: 1,
      row: 3,
      column: 2,
    })
    expect(parseReservationResourceKey('ChargingStation(2)')).toEqual({
      type: 'ChargingStation',
      layer: 2,
    })
    expect(parseReservationResourceKey('HoistAccess(LIFT-01,2)')).toEqual({
      type: 'HoistAccess',
      hoistId: 'LIFT-01',
      layer: 2,
    })
    expect(parseReservationResourceKey('HoistCabin(LIFT-01)')).toEqual({
      type: 'HoistCabin',
      hoistId: 'LIFT-01',
    })
    expect(parseReservationResourceKey('HoistShaft(LIFT-02)')).toEqual({
      type: 'HoistShaft',
      hoistId: 'LIFT-02',
    })
    expect(parseReservationResourceKey('Unknown(x)')).toBeNull()
  })

  it('formatDateTime 与枚举映射返回友好中文文本', () => {
    expect(formatDateTime(null)).toBe('--')
    expect(formatDateTime('2026-11-30T12:34:56Z')).toMatch(/^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$/)
    expect(getTaskTypeLabel('Clearance')).toBe('清障移库')
    expect(getTaskTypeLabel('Restore')).toBe('恢复原位')
    expect(getDeviceStateMeta('Fault')).toEqual({ label: '故障', type: 'danger' })
  })
})
```

- [ ] **Step 3: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/api/__tests__/http.spec.ts src/utils/__tests__/formatters.spec.ts
```
Expected: FAIL（`unwrapVoid` 与 `@/utils/formatters` 尚未定义）

- [ ] **Step 4: 实现 `unwrapVoid`、三个契约类型文件与 `formatters.ts`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/api/http.ts` 末尾追加：

```ts
export async function unwrapVoid(
  request: Promise<AxiosResponse<ApiResponse<unknown>>>,
): Promise<string> {
  const response = await request
  const body = response.data
  if (!body || !body.success) {
    throw new ApiError(response.status, body?.message || '操作失败')
  }
  return body.message ?? ''
}
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts`：

```ts
export type LocationStatus = 'Free' | 'Occupied' | 'Locked' | 'Reserved' | 'Disabled'

export type ContainerStatus = 'InStock' | 'Staged' | 'InTransit' | 'Outbound'

export type InventoryTransactionType = 'Inbound' | 'Outbound' | 'Move' | 'Clearance' | 'Restore'

export type InboundOrderStatus = 'Created' | 'Receiving' | 'Completed' | 'Cancelled'

export type OutboundOrderStatus = 'Created' | 'Allocated' | 'Picking' | 'Completed' | 'Cancelled'

export type MoveOrderStatus = 'Created' | 'Executing' | 'Completed' | 'Failed' | 'Cancelled'

export interface ItemDto {
  id: number
  sku: string
  name: string
  specification: string | null
}

export interface CreateItemRequest {
  sku: string
  name: string
  specification?: string | null
}

export interface UpdateItemRequest {
  name: string
  specification?: string | null
}

export interface LocationDto {
  id: number
  code: string
  row: number
  column: number
  layer: number
  status: LocationStatus
}

export interface ContainerViewDto {
  id: number
  barcode: string
  itemId: number
  sku: string
  itemName: string
  quantity: number
  status: ContainerStatus
  locationId: number | null
  locationCode: string | null
  row: number | null
  column: number | null
  layer: number | null
  stagingBufferId: number | null
  originalLocationId: number | null
  stagedByTaskId: number | null
}

export interface InventoryTransactionViewDto {
  id: number
  type: InventoryTransactionType
  itemId: number
  sku: string
  itemName: string
  quantity: number
  containerId: number | null
  containerBarcode: string | null
  fromLocationId: number | null
  fromLocationCode: string | null
  toLocationId: number | null
  toLocationCode: string | null
  fromBufferId: number | null
  toBufferId: number | null
  orderNo: string | null
  occurredAt: string
}

export interface CreateOrderLineRequest {
  itemId: number
  quantity: number
}

export interface InboundOrderLineDto {
  id: number
  itemId: number
  quantity: number
  targetLocationId: number | null
}

export interface InboundOrderDto {
  id: number
  orderNo: string
  status: InboundOrderStatus
  createdAt: string
  lines: InboundOrderLineDto[]
}

export interface CreateInboundOrderRequest {
  orderNo?: string | null
  lines: CreateOrderLineRequest[]
}

export interface OutboundOrderLineDto {
  id: number
  itemId: number
  quantity: number
  containerId: number | null
  sourceLocationId: number | null
}

export interface OutboundOrderDto {
  id: number
  orderNo: string
  status: OutboundOrderStatus
  createdAt: string
  lines: OutboundOrderLineDto[]
}

export interface CreateOutboundOrderRequest {
  orderNo?: string | null
  lines: CreateOrderLineRequest[]
}

export interface MoveOrderLineDto {
  id: number
  containerId: number
  sourceLocationId: number | null
  sourceBufferId: number | null
  targetLocationId: number | null
  targetBufferId: number | null
}

export interface MoveOrderDto {
  id: number
  orderNo: string
  status: MoveOrderStatus
  parentTaskId: number | null
  createdAt: string
  lines: MoveOrderLineDto[]
}

export interface CreateMoveOrderRequest {
  containerId: number
  targetLocationId: number
}
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/types/wcs.ts`：

```ts
import type { DeviceKind } from './layout'
import type {
  DeviceChargingState,
  DeviceRunState,
  TaskStepStatus,
  TransferTaskStatus,
  TransferTaskType,
} from './realtime'

export type ReservationResourceType =
  | 'Cell'
  | 'ChargingStation'
  | 'Buffer'
  | 'HoistAccess'
  | 'HoistCabin'
  | 'HoistShaft'

export type ReservationKind = 'Physical' | 'Window' | 'Exclusive'

export type TaskEventType = 'ReservationWait' | 'Reroute' | 'Clearance' | 'Restore' | 'Fault'

export type ChargingPriority = 'Low' | 'Normal' | 'High'

export interface DeviceViewDto {
  deviceId: string
  kind: DeviceKind
  port: number
  isConnected: boolean
  state: DeviceRunState
  batteryLevel: number | null
  chargingState: DeviceChargingState
  row: number | null
  column: number | null
  layer: number | null
  isLoaded: boolean
  inHoist: boolean
  hoistId: string | null
  updatedAt: string
}

export interface ReservationViewDto {
  resourceKey: string
  resourceType: ReservationResourceType
  deviceId: string
  taskId: number | null
  kind: ReservationKind
  direction: string
  acquiredAt: string
}

export interface TransferTaskDto {
  id: number
  taskNo: string
  type: TransferTaskType
  priority: number
  status: TransferTaskStatus
  sourceCode: string
  targetCode: string
  orderNo: string | null
  parentTaskId: number | null
  rerouteCount: number
  waitingForClearance: boolean
  errorCode: string | null
  createdAt: string
  startedAt: string | null
  finishedAt: string | null
}

export interface TaskStepDto {
  id: number
  transferTaskId: number
  deviceId: string
  command: string
  argsJson: string
  segmentIndex: number
  resourceKey: string | null
  fromRow: number | null
  fromColumn: number | null
  fromLayer: number | null
  toRow: number | null
  toColumn: number | null
  toLayer: number | null
  status: TaskStepStatus
  errorCode: string | null
  createdAt: string
  startedAt: string | null
  finishedAt: string | null
}

export interface TaskEventDto {
  id: number
  transferTaskId: number
  type: TaskEventType
  detail: string
  occurredAt: string
}

export interface ChargingPolicyDto {
  id: number
  deviceId: string | null
  lowBatteryThreshold: number
  criticalBatteryThreshold: number
  targetChargeLevel: number
  allowChargeDuringTask: boolean
  chargeTaskPriority: ChargingPriority
}

export interface UpdateChargingPolicyRequest {
  lowBatteryThreshold: number
  criticalBatteryThreshold: number
  targetChargeLevel: number
  allowChargeDuringTask: boolean
  chargeTaskPriority: ChargingPriority
}

export interface SimulationSettingDto {
  id: number
  travelSecondsPerCell: number
  forkSecondsPerOperation: number
  conveyorSecondsPerSegment: number
  liftSecondsPerLayer: number
  batteryDrainPerCell: number
  forkBatteryDrain: number
  chargeRatePerSecond: number
  targetChargeLevel: number
  statusReportIntervalSeconds: number
  randomFailureRate: number
  failOnTaskNumber: number
  waitTimeoutSeconds: number
  rerouteLimit: number
}

export type UpdateSimulationSettingRequest = Omit<SimulationSettingDto, 'id'>
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/types/system.ts`：

```ts
import type { UserRole } from './auth'

export interface UserSummaryDto {
  id: string
  userName: string
  displayName: string
  isActive: boolean
  createdAt: string
  roles: UserRole[]
}

export interface CreateUserRequest {
  userName: string
  password: string
  displayName: string
  roles: UserRole[]
  email?: string | null
}

export interface UpdateUserRequest {
  displayName: string
  isActive: boolean
}

export interface UpdateUserRolesRequest {
  roles: UserRole[]
}

export interface ResetUserPasswordRequest {
  newPassword: string
}

export interface RoleDto {
  id: string
  name: string
}

export interface OperationLogDto {
  id: number
  category: string
  message: string
  userName: string | null
  occurredAt: string
}
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/utils/formatters.ts`：

```ts
import type { DeviceKind } from '@/types/layout'
import type {
  DeviceChargingState,
  DeviceRunState,
  TaskStepStatus,
  TransferTaskStatus,
  TransferTaskType,
} from '@/types/realtime'
import type { TaskEventType } from '@/types/wcs'
import type {
  ContainerStatus,
  InboundOrderStatus,
  InventoryTransactionType,
  LocationStatus,
  MoveOrderStatus,
  OutboundOrderStatus,
} from '@/types/wms'

export type TagType = 'primary' | 'success' | 'warning' | 'danger' | 'info'

export interface StatusMeta {
  label: string
  type: TagType
}

export type ParsedReservationResource =
  | { type: 'Cell'; layer: number; row: number; column: number }
  | { type: 'Buffer'; layer: number; row: number; column: number }
  | { type: 'ChargingStation'; layer: number }
  | { type: 'HoistAccess'; hoistId: string; layer: number }
  | { type: 'HoistCabin'; hoistId: string }
  | { type: 'HoistShaft'; hoistId: string }

function pad2(n: number): string {
  return String(n).padStart(2, '0')
}

export function formatDateTime(value: string | null | undefined): string {
  if (!value) return '--'
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return value
  return `${date.getFullYear()}-${pad2(date.getMonth() + 1)}-${pad2(date.getDate())} ${pad2(date.getHours())}:${pad2(date.getMinutes())}:${pad2(date.getSeconds())}`
}

export function formatCoord(
  row: number | null | undefined,
  column: number | null | undefined,
  layer: number | null | undefined,
): string {
  if (row == null || column == null || layer == null) return '--'
  return `R${row}-C${pad2(column)}-L${layer}`
}

export function formatDeviceLocation(device: {
  kind: DeviceKind
  row: number | null
  column: number | null
  layer: number | null
  inHoist: boolean
  hoistId: string | null
}): string {
  if (device.kind === 'Lift') {
    return device.layer != null ? `轿厢当前第 ${device.layer} 层` : '--'
  }
  if (device.kind === 'Conveyor') {
    return device.row != null && device.column != null && device.layer != null
      ? `站台 ${formatCoord(device.row, device.column, device.layer)}`
      : '站台输送线'
  }
  if (device.inHoist) {
    const hoist = device.hoistId || '提升机'
    return device.layer != null ? `轿厢(${hoist}) · L${device.layer}` : `轿厢(${hoist})`
  }
  return formatCoord(device.row, device.column, device.layer)
}

export function parseReservationResourceKey(key: string): ParsedReservationResource | null {
  const cellMatch = /^Cell\((\d+),(\d+),(\d+)\)$/.exec(key)
  if (cellMatch) {
    return {
      type: 'Cell',
      layer: Number(cellMatch[1]),
      row: Number(cellMatch[2]),
      column: Number(cellMatch[3]),
    }
  }
  const bufferMatch = /^Buffer\((\d+),(\d+),(\d+)\)$/.exec(key)
  if (bufferMatch) {
    return {
      type: 'Buffer',
      layer: Number(bufferMatch[1]),
      row: Number(bufferMatch[2]),
      column: Number(bufferMatch[3]),
    }
  }
  const chargingMatch = /^ChargingStation\((\d+)\)$/.exec(key)
  if (chargingMatch) {
    return { type: 'ChargingStation', layer: Number(chargingMatch[1]) }
  }
  const hoistAccessMatch = /^HoistAccess\(([^,]+),(\d+)\)$/.exec(key)
  if (hoistAccessMatch) {
    return {
      type: 'HoistAccess',
      hoistId: hoistAccessMatch[1],
      layer: Number(hoistAccessMatch[2]),
    }
  }
  const hoistCabinMatch = /^HoistCabin\(([^)]+)\)$/.exec(key)
  if (hoistCabinMatch) {
    return { type: 'HoistCabin', hoistId: hoistCabinMatch[1] }
  }
  const hoistShaftMatch = /^HoistShaft\(([^)]+)\)$/.exec(key)
  if (hoistShaftMatch) {
    return { type: 'HoistShaft', hoistId: hoistShaftMatch[1] }
  }
  return null
}

export const DEVICE_KIND_LABELS: Record<DeviceKind, string> = {
  Shuttle: '四向穿梭车',
  Lift: '提升机',
  Conveyor: '输送线',
}

export const DEVICE_STATE_META: Record<DeviceRunState, StatusMeta> = {
  Idle: { label: '空闲', type: 'success' },
  Busy: { label: '作业中', type: 'primary' },
  Charging: { label: '充电中', type: 'warning' },
  Fault: { label: '故障', type: 'danger' },
  Offline: { label: '离线', type: 'info' },
}

export const CHARGING_STATE_META: Record<DeviceChargingState, StatusMeta> = {
  NotCharging: { label: '未充电', type: 'info' },
  Charging: { label: '充电中', type: 'warning' },
  FullyCharged: { label: '已充满', type: 'success' },
}

export const LOCATION_STATUS_META: Record<LocationStatus, StatusMeta> = {
  Free: { label: '空闲', type: 'success' },
  Occupied: { label: '占用', type: 'primary' },
  Locked: { label: '入库锁定', type: 'warning' },
  Reserved: { label: '出库预留', type: 'warning' },
  Disabled: { label: '禁用', type: 'info' },
}

export const CONTAINER_STATUS_META: Record<ContainerStatus, StatusMeta> = {
  InStock: { label: '在库', type: 'success' },
  Staged: { label: '清障暂存', type: 'warning' },
  InTransit: { label: '在途', type: 'primary' },
  Outbound: { label: '已出库', type: 'info' },
}

export const INVENTORY_TX_META: Record<InventoryTransactionType, StatusMeta> = {
  Inbound: { label: '入库', type: 'success' },
  Outbound: { label: '出库', type: 'primary' },
  Move: { label: '移库', type: 'info' },
  Clearance: { label: '清障移入', type: 'warning' },
  Restore: { label: '清障恢复', type: 'success' },
}

export const INBOUND_STATUS_META: Record<InboundOrderStatus, StatusMeta> = {
  Created: { label: '已创建', type: 'info' },
  Receiving: { label: '收货中', type: 'primary' },
  Completed: { label: '已完成', type: 'success' },
  Cancelled: { label: '已取消', type: 'danger' },
}

export const OUTBOUND_STATUS_META: Record<OutboundOrderStatus, StatusMeta> = {
  Created: { label: '已创建', type: 'info' },
  Allocated: { label: '已分配', type: 'warning' },
  Picking: { label: '拣货中', type: 'primary' },
  Completed: { label: '已完成', type: 'success' },
  Cancelled: { label: '已取消', type: 'danger' },
}

export const MOVE_STATUS_META: Record<MoveOrderStatus, StatusMeta> = {
  Created: { label: '已创建', type: 'info' },
  Executing: { label: '执行中', type: 'primary' },
  Completed: { label: '已完成', type: 'success' },
  Failed: { label: '失败', type: 'danger' },
  Cancelled: { label: '已取消', type: 'info' },
}

export const TASK_TYPE_META: Record<TransferTaskType, StatusMeta> = {
  Inbound: { label: '入库任务', type: 'success' },
  Outbound: { label: '出库任务', type: 'primary' },
  Move: { label: '业务移库', type: 'info' },
  Clearance: { label: '清障移库', type: 'warning' },
  Restore: { label: '恢复原位', type: 'warning' },
  Charge: { label: '自动充电', type: 'success' },
  LeaveCharger: { label: '充满离桩', type: 'info' },
}

export const TASK_STATUS_META: Record<TransferTaskStatus, StatusMeta> = {
  Queued: { label: '排队中', type: 'info' },
  Executing: { label: '执行中', type: 'primary' },
  Completed: { label: '已完成', type: 'success' },
  Failed: { label: '失败', type: 'danger' },
}

export const TASK_STEP_STATUS_META: Record<TaskStepStatus, StatusMeta> = {
  Pending: { label: '待下发', type: 'info' },
  Dispatching: { label: '下发中', type: 'primary' },
  Accepted: { label: '已受理', type: 'primary' },
  Running: { label: '执行中', type: 'warning' },
  Completed: { label: '已完成', type: 'success' },
  Failed: { label: '失败', type: 'danger' },
  TimedOut: { label: '超时', type: 'danger' },
}

export const TASK_EVENT_TYPE_META: Record<TaskEventType, StatusMeta> = {
  ReservationWait: { label: '等待预约', type: 'warning' },
  Reroute: { label: '超时改道', type: 'warning' },
  Clearance: { label: '清障调度', type: 'primary' },
  Restore: { label: '恢复原位', type: 'success' },
  Fault: { label: '故障/重发', type: 'danger' },
}

export function getTaskTypeLabel(type: TransferTaskType): string {
  return TASK_TYPE_META[type]?.label ?? type
}

export function getDeviceStateMeta(state: DeviceRunState): StatusMeta {
  return DEVICE_STATE_META[state] ?? { label: state, type: 'info' }
}
```

- [ ] **Step 5: 运行单测与类型检查验证通过**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/api/__tests__/http.spec.ts src/utils/__tests__/formatters.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }
```
Expected: PASS

- [ ] **Step 6: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/package.json WcsDemoSolution/src/WcsDemo.Web/package-lock.json WcsDemoSolution/src/WcsDemo.Web/src/api/http.ts WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/http.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts WcsDemoSolution/src/WcsDemo.Web/src/types/wcs.ts WcsDemoSolution/src/WcsDemo.Web/src/types/system.ts WcsDemoSolution/src/WcsDemo.Web/src/utils/formatters.ts WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/formatters.spec.ts
git commit -m "feat(web): 引入 ECharts、补全领域契约类型与通用格式化工具"
```

---

### Task 2: 模块化 API 客户端层（WMS 业务 / WCS 设备与任务 / 参数配置 / 系统管理）

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/items.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/locations.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/inventory.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/orders.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/devices.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/tasks.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/settings.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/system.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/businessApis.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/wcsAndSystemApis.spec.ts`

**Interfaces:**
- Consumes: `src/api/http.ts`（`httpClient`、`unwrapData`、`unwrapVoid`）、`src/types/api.ts`、`src/types/wms.ts`、`src/types/wcs.ts`、`src/types/system.ts`
- Produces:
  - `items.ts`: `listItemsApi`、`createItemApi`、`updateItemApi`
  - `locations.ts`: `listLocationsApi`、`enableLocationApi`、`disableLocationApi`
  - `inventory.ts`: `listContainersApi`、`getContainerByIdApi`、`listInventoryTransactionsApi`
  - `orders.ts`: `listInboundOrdersApi`、`createInboundOrderApi`、`getInboundOrderApi`、`receiveInboundOrderApi`、`cancelInboundOrderApi`、`listOutboundOrdersApi`、`createOutboundOrderApi`、`getOutboundOrderApi`、`allocateOutboundOrderApi`、`pickOutboundOrderApi`、`cancelOutboundOrderApi`、`listMoveOrdersApi`、`createMoveOrderApi`、`getMoveOrderApi`
  - `devices.ts`: `listDevicesApi`、`getDeviceApi`、`listReservationsApi`、`clearDeviceFaultApi`、`queryDeviceStatusApi`
  - `tasks.ts`: `listTasksApi`、`getTaskByNoApi`、`listTaskStepsApi`、`listTaskEventsApi`、`requeueTaskApi`
  - `settings.ts`: `listChargingPoliciesApi`、`updateGlobalChargingPolicyApi`、`upsertDeviceChargingPolicyApi`、`getSimulationSettingApi`、`updateSimulationSettingApi`
  - `system.ts`: `listUsersApi`、`createUserApi`、`updateUserApi`、`updateUserRolesApi`、`resetUserPasswordApi`、`listRolesApi`、`listOperationLogsApi`

- [ ] **Step 1: 编写 API 契约失败测试**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/businessApis.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { httpClient } from '@/api/http'
import { listItemsApi, createItemApi, updateItemApi } from '@/api/items'
import { listLocationsApi, enableLocationApi, disableLocationApi } from '@/api/locations'
import { listContainersApi, listInventoryTransactionsApi } from '@/api/inventory'
import {
  listInboundOrdersApi,
  createInboundOrderApi,
  receiveInboundOrderApi,
  cancelInboundOrderApi,
  allocateOutboundOrderApi,
  pickOutboundOrderApi,
  createMoveOrderApi,
} from '@/api/orders'

describe('WMS 业务 API 客户端', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
  })

  it('物料与库位接口使用正确路径与参数', async () => {
    const getSpy = vi.spyOn(httpClient, 'get').mockResolvedValue({
      status: 200,
      data: { success: true, data: [], message: null },
    })
    const postSpy = vi.spyOn(httpClient, 'post').mockResolvedValue({
      status: 200,
      data: { success: true, data: { id: 1, sku: 'SKU-1', name: '电机', specification: null }, message: null },
    })
    const putSpy = vi.spyOn(httpClient, 'put').mockResolvedValue({
      status: 200,
      data: { success: true, data: { id: 1, sku: 'SKU-1', name: '伺服电机', specification: '24V' }, message: null },
    })

    await listItemsApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/items')

    await createItemApi({ sku: 'SKU-1', name: '电机' })
    expect(postSpy).toHaveBeenCalledWith('/v1/items', { sku: 'SKU-1', name: '电机' })

    await updateItemApi(1, { name: '伺服电机', specification: '24V' })
    expect(putSpy).toHaveBeenCalledWith('/v1/items/1', { name: '伺服电机', specification: '24V' })

    await listLocationsApi({ status: 'Free', layer: 2 })
    expect(getSpy).toHaveBeenCalledWith('/v1/locations', { params: { status: 'Free', layer: 2 } })

    await enableLocationApi(7)
    expect(postSpy).toHaveBeenCalledWith('/v1/locations/7/enable')

    await disableLocationApi(7)
    expect(postSpy).toHaveBeenCalledWith('/v1/locations/7/disable')
  })

  it('库存与单据流转接口正确拼装路由与查询参数', async () => {
    const getSpy = vi.spyOn(httpClient, 'get').mockResolvedValue({
      status: 200,
      data: { success: true, data: [], message: null },
    })
    const postSpy = vi.spyOn(httpClient, 'post').mockResolvedValue({
      status: 200,
      data: { success: true, data: { id: 1, orderNo: 'IN-001', status: 'Created', createdAt: '', lines: [] }, message: null },
    })

    await listContainersApi({ sku: 'SKU-1', status: 'Staged' })
    expect(getSpy).toHaveBeenCalledWith('/v1/inventory/containers', {
      params: { sku: 'SKU-1', status: 'Staged' },
    })

    await listInventoryTransactionsApi({ containerId: 9, take: 200 })
    expect(getSpy).toHaveBeenCalledWith('/v1/inventory/transactions', {
      params: { containerId: 9, take: 200 },
    })

    await listInboundOrdersApi('Receiving')
    expect(getSpy).toHaveBeenCalledWith('/v1/inbound-orders', { params: { status: 'Receiving' } })

    await createInboundOrderApi({ lines: [{ itemId: 1, quantity: 10 }] })
    expect(postSpy).toHaveBeenCalledWith('/v1/inbound-orders', { lines: [{ itemId: 1, quantity: 10 }] })

    await receiveInboundOrderApi('IN-001')
    expect(postSpy).toHaveBeenCalledWith('/v1/inbound-orders/IN-001/receive')

    await cancelInboundOrderApi('IN-001')
    expect(postSpy).toHaveBeenCalledWith('/v1/inbound-orders/IN-001/cancel')

    await allocateOutboundOrderApi('OUT-001')
    expect(postSpy).toHaveBeenCalledWith('/v1/outbound-orders/OUT-001/allocate')

    await pickOutboundOrderApi('OUT-001')
    expect(postSpy).toHaveBeenCalledWith('/v1/outbound-orders/OUT-001/pick')

    await createMoveOrderApi({ containerId: 3, targetLocationId: 12 })
    expect(postSpy).toHaveBeenCalledWith('/v1/move-orders', { containerId: 3, targetLocationId: 12 })
  })
})
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/wcsAndSystemApis.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { httpClient } from '@/api/http'
import {
  listDevicesApi,
  listReservationsApi,
  clearDeviceFaultApi,
  queryDeviceStatusApi,
} from '@/api/devices'
import { listTasksApi, listTaskStepsApi, listTaskEventsApi, requeueTaskApi } from '@/api/tasks'
import {
  listChargingPoliciesApi,
  updateGlobalChargingPolicyApi,
  upsertDeviceChargingPolicyApi,
  getSimulationSettingApi,
  updateSimulationSettingApi,
} from '@/api/settings'
import {
  listUsersApi,
  createUserApi,
  updateUserRolesApi,
  resetUserPasswordApi,
  listRolesApi,
  listOperationLogsApi,
} from '@/api/system'

describe('WCS、参数配置与系统管理 API 客户端', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
  })

  it('设备控制接口使用 unwrapVoid 处理 data=null 的成功响应', async () => {
    const getSpy = vi.spyOn(httpClient, 'get').mockResolvedValue({
      status: 200,
      data: { success: true, data: [], message: null },
    })
    const postSpy = vi.spyOn(httpClient, 'post').mockResolvedValue({
      status: 200,
      data: { success: true, data: null, message: '已向设备 SHUTTLE-01 发送清故障指令' },
    })

    await listDevicesApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/devices')

    await listReservationsApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/devices/reservations')

    const clearMsg = await clearDeviceFaultApi('SHUTTLE-01')
    expect(postSpy).toHaveBeenCalledWith('/v1/devices/SHUTTLE-01/clear-fault')
    expect(clearMsg).toContain('清故障')

    await queryDeviceStatusApi('SHUTTLE-01')
    expect(postSpy).toHaveBeenCalledWith('/v1/devices/SHUTTLE-01/query-status')
  })

  it('任务、充电策略、仿真参数与系统接口路由正确', async () => {
    const getSpy = vi.spyOn(httpClient, 'get').mockResolvedValue({
      status: 200,
      data: { success: true, data: [], message: null },
    })
    const postSpy = vi.spyOn(httpClient, 'post').mockResolvedValue({
      status: 200,
      data: { success: true, data: { id: 1 }, message: null },
    })
    const putSpy = vi.spyOn(httpClient, 'put').mockResolvedValue({
      status: 200,
      data: { success: true, data: { id: 1 }, message: null },
    })

    await listTasksApi({ status: 'Failed', type: 'Clearance', take: 100 })
    expect(getSpy).toHaveBeenCalledWith('/v1/tasks', {
      params: { status: 'Failed', type: 'Clearance', take: 100 },
    })
    await listTaskStepsApi(5)
    expect(getSpy).toHaveBeenCalledWith('/v1/tasks/5/steps')
    await listTaskEventsApi(5)
    expect(getSpy).toHaveBeenCalledWith('/v1/tasks/5/events')
    await requeueTaskApi(5)
    expect(postSpy).toHaveBeenCalledWith('/v1/tasks/5/requeue')

    await listChargingPoliciesApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/settings/charging-policies')
    await updateGlobalChargingPolicyApi({
      lowBatteryThreshold: 20,
      criticalBatteryThreshold: 10,
      targetChargeLevel: 90,
      allowChargeDuringTask: false,
      chargeTaskPriority: 'High',
    })
    expect(putSpy).toHaveBeenCalledWith('/v1/settings/charging-policy', expect.any(Object))
    await upsertDeviceChargingPolicyApi('SHUTTLE-01', {
      lowBatteryThreshold: 25,
      criticalBatteryThreshold: 12,
      targetChargeLevel: 95,
      allowChargeDuringTask: false,
      chargeTaskPriority: 'High',
    })
    expect(putSpy).toHaveBeenCalledWith('/v1/settings/charging-policies/SHUTTLE-01', expect.any(Object))
    await getSimulationSettingApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/settings/simulation')
    await updateSimulationSettingApi({
      travelSecondsPerCell: 1,
      forkSecondsPerOperation: 2,
      conveyorSecondsPerSegment: 1.5,
      liftSecondsPerLayer: 4,
      batteryDrainPerCell: 0.2,
      forkBatteryDrain: 0.5,
      chargeRatePerSecond: 0.5,
      targetChargeLevel: 90,
      statusReportIntervalSeconds: 2,
      randomFailureRate: 0.01,
      failOnTaskNumber: 0,
      waitTimeoutSeconds: 60,
      rerouteLimit: 0,
    })
    expect(putSpy).toHaveBeenCalledWith('/v1/settings/simulation', expect.any(Object))

    await listUsersApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/users')
    await createUserApi({
      userName: 'op1',
      password: 'Password@123',
      displayName: '操作员1',
      roles: ['Operator'],
    })
    expect(postSpy).toHaveBeenCalledWith('/v1/users', expect.objectContaining({ userName: 'op1' }))
    await updateUserRolesApi('u-1', { roles: ['Admin'] })
    expect(putSpy).toHaveBeenCalledWith('/v1/users/u-1/roles', { roles: ['Admin'] })
    await resetUserPasswordApi('u-1', { newPassword: 'NewPassword@123' })
    expect(putSpy).toHaveBeenCalledWith('/v1/users/u-1/password', { newPassword: 'NewPassword@123' })
    await listRolesApi()
    expect(getSpy).toHaveBeenCalledWith('/v1/roles')
    await listOperationLogsApi(200)
    expect(getSpy).toHaveBeenCalledWith('/v1/operation-logs', { params: { take: 200 } })
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/api/__tests__/businessApis.spec.ts src/api/__tests__/wcsAndSystemApis.spec.ts
```
Expected: FAIL（对应 API 文件尚未创建）

- [ ] **Step 3: 实现 8 个模块化 API 文件**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/api/items.ts`：

```ts
import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { CreateItemRequest, ItemDto, UpdateItemRequest } from '@/types/wms'

export function listItemsApi(): Promise<ItemDto[]> {
  return unwrapData(httpClient.get<ApiResponse<ItemDto[]>>('/v1/items'))
}

export function createItemApi(payload: CreateItemRequest): Promise<ItemDto> {
  return unwrapData(httpClient.post<ApiResponse<ItemDto>>('/v1/items', payload))
}

export function updateItemApi(id: number, payload: UpdateItemRequest): Promise<ItemDto> {
  return unwrapData(httpClient.put<ApiResponse<ItemDto>>(`/v1/items/${id}`, payload))
}
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/api/locations.ts`：

```ts
import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { LocationDto, LocationStatus } from '@/types/wms'

export interface ListLocationsQuery {
  status?: LocationStatus | null
  layer?: number | null
}

export function listLocationsApi(query?: ListLocationsQuery): Promise<LocationDto[]> {
  const params: Record<string, string | number> = {}
  if (query?.status) params.status = query.status
  if (query?.layer != null) params.layer = query.layer
  return unwrapData(httpClient.get<ApiResponse<LocationDto[]>>('/v1/locations', { params }))
}

export function enableLocationApi(id: number): Promise<LocationDto> {
  return unwrapData(httpClient.post<ApiResponse<LocationDto>>(`/v1/locations/${id}/enable`))
}

export function disableLocationApi(id: number): Promise<LocationDto> {
  return unwrapData(httpClient.post<ApiResponse<LocationDto>>(`/v1/locations/${id}/disable`))
}
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/api/inventory.ts`：

```ts
import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { ContainerStatus, ContainerViewDto, InventoryTransactionViewDto } from '@/types/wms'

export interface ListContainersQuery {
  sku?: string | null
  itemId?: number | null
  status?: ContainerStatus | null
}

export interface ListTransactionsQuery {
  containerId?: number | null
  take?: number
}

export function listContainersApi(query?: ListContainersQuery): Promise<ContainerViewDto[]> {
  const params: Record<string, string | number> = {}
  if (query?.sku?.trim()) params.sku = query.sku.trim()
  if (query?.itemId != null) params.itemId = query.itemId
  if (query?.status) params.status = query.status
  return unwrapData(httpClient.get<ApiResponse<ContainerViewDto[]>>('/v1/inventory/containers', { params }))
}

export function getContainerByIdApi(id: number): Promise<ContainerViewDto> {
  return unwrapData(httpClient.get<ApiResponse<ContainerViewDto>>(`/v1/inventory/containers/${id}`))
}

export function listInventoryTransactionsApi(
  query?: ListTransactionsQuery,
): Promise<InventoryTransactionViewDto[]> {
  const params: Record<string, number> = {}
  if (query?.containerId != null) params.containerId = query.containerId
  if (query?.take != null) params.take = query.take
  return unwrapData(
    httpClient.get<ApiResponse<InventoryTransactionViewDto[]>>('/v1/inventory/transactions', { params }),
  )
}
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/api/orders.ts`：

```ts
import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type {
  CreateInboundOrderRequest,
  CreateMoveOrderRequest,
  CreateOutboundOrderRequest,
  InboundOrderDto,
  InboundOrderStatus,
  MoveOrderDto,
  MoveOrderStatus,
  OutboundOrderDto,
  OutboundOrderStatus,
} from '@/types/wms'

export function listInboundOrdersApi(status?: InboundOrderStatus | null): Promise<InboundOrderDto[]> {
  const params: Record<string, string> = {}
  if (status) params.status = status
  return unwrapData(httpClient.get<ApiResponse<InboundOrderDto[]>>('/v1/inbound-orders', { params }))
}

export function createInboundOrderApi(payload: CreateInboundOrderRequest): Promise<InboundOrderDto> {
  return unwrapData(httpClient.post<ApiResponse<InboundOrderDto>>('/v1/inbound-orders', payload))
}

export function getInboundOrderApi(orderNo: string): Promise<InboundOrderDto> {
  return unwrapData(
    httpClient.get<ApiResponse<InboundOrderDto>>(`/v1/inbound-orders/${encodeURIComponent(orderNo)}`),
  )
}

export function receiveInboundOrderApi(orderNo: string): Promise<InboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<InboundOrderDto>>(`/v1/inbound-orders/${encodeURIComponent(orderNo)}/receive`),
  )
}

export function cancelInboundOrderApi(orderNo: string): Promise<InboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<InboundOrderDto>>(`/v1/inbound-orders/${encodeURIComponent(orderNo)}/cancel`),
  )
}

export function listOutboundOrdersApi(status?: OutboundOrderStatus | null): Promise<OutboundOrderDto[]> {
  const params: Record<string, string> = {}
  if (status) params.status = status
  return unwrapData(httpClient.get<ApiResponse<OutboundOrderDto[]>>('/v1/outbound-orders', { params }))
}

export function createOutboundOrderApi(payload: CreateOutboundOrderRequest): Promise<OutboundOrderDto> {
  return unwrapData(httpClient.post<ApiResponse<OutboundOrderDto>>('/v1/outbound-orders', payload))
}

export function getOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.get<ApiResponse<OutboundOrderDto>>(`/v1/outbound-orders/${encodeURIComponent(orderNo)}`),
  )
}

export function allocateOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<OutboundOrderDto>>(
      `/v1/outbound-orders/${encodeURIComponent(orderNo)}/allocate`,
    ),
  )
}

export function pickOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<OutboundOrderDto>>(`/v1/outbound-orders/${encodeURIComponent(orderNo)}/pick`),
  )
}

export function cancelOutboundOrderApi(orderNo: string): Promise<OutboundOrderDto> {
  return unwrapData(
    httpClient.post<ApiResponse<OutboundOrderDto>>(`/v1/outbound-orders/${encodeURIComponent(orderNo)}/cancel`),
  )
}

export function listMoveOrdersApi(status?: MoveOrderStatus | null): Promise<MoveOrderDto[]> {
  const params: Record<string, string> = {}
  if (status) params.status = status
  return unwrapData(httpClient.get<ApiResponse<MoveOrderDto[]>>('/v1/move-orders', { params }))
}

export function createMoveOrderApi(payload: CreateMoveOrderRequest): Promise<MoveOrderDto> {
  return unwrapData(httpClient.post<ApiResponse<MoveOrderDto>>('/v1/move-orders', payload))
}

export function getMoveOrderApi(orderNo: string): Promise<MoveOrderDto> {
  return unwrapData(
    httpClient.get<ApiResponse<MoveOrderDto>>(`/v1/move-orders/${encodeURIComponent(orderNo)}`),
  )
}
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/api/devices.ts`：

```ts
import { httpClient, unwrapData, unwrapVoid } from './http'
import type { ApiResponse } from '@/types/api'
import type { DeviceViewDto, ReservationViewDto } from '@/types/wcs'

export function listDevicesApi(): Promise<DeviceViewDto[]> {
  return unwrapData(httpClient.get<ApiResponse<DeviceViewDto[]>>('/v1/devices'))
}

export function getDeviceApi(deviceId: string): Promise<DeviceViewDto> {
  return unwrapData(
    httpClient.get<ApiResponse<DeviceViewDto>>(`/v1/devices/${encodeURIComponent(deviceId)}`),
  )
}

export function listReservationsApi(): Promise<ReservationViewDto[]> {
  return unwrapData(httpClient.get<ApiResponse<ReservationViewDto[]>>('/v1/devices/reservations'))
}

export function clearDeviceFaultApi(deviceId: string): Promise<string> {
  return unwrapVoid(
    httpClient.post<ApiResponse<null>>(`/v1/devices/${encodeURIComponent(deviceId)}/clear-fault`),
  )
}

export function queryDeviceStatusApi(deviceId: string): Promise<string> {
  return unwrapVoid(
    httpClient.post<ApiResponse<null>>(`/v1/devices/${encodeURIComponent(deviceId)}/query-status`),
  )
}
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/api/tasks.ts`：

```ts
import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { TransferTaskStatus, TransferTaskType } from '@/types/realtime'
import type { TaskEventDto, TaskStepDto, TransferTaskDto } from '@/types/wcs'

export interface ListTasksQuery {
  status?: TransferTaskStatus | null
  type?: TransferTaskType | null
  take?: number
}

export function listTasksApi(query?: ListTasksQuery): Promise<TransferTaskDto[]> {
  const params: Record<string, string | number> = {}
  if (query?.status) params.status = query.status
  if (query?.type) params.type = query.type
  if (query?.take != null) params.take = query.take
  return unwrapData(httpClient.get<ApiResponse<TransferTaskDto[]>>('/v1/tasks', { params }))
}

export function getTaskByNoApi(taskNo: string): Promise<TransferTaskDto> {
  return unwrapData(
    httpClient.get<ApiResponse<TransferTaskDto>>(`/v1/tasks/${encodeURIComponent(taskNo)}`),
  )
}

export function listTaskStepsApi(taskId: number): Promise<TaskStepDto[]> {
  return unwrapData(httpClient.get<ApiResponse<TaskStepDto[]>>(`/v1/tasks/${taskId}/steps`))
}

export function listTaskEventsApi(taskId: number): Promise<TaskEventDto[]> {
  return unwrapData(httpClient.get<ApiResponse<TaskEventDto[]>>(`/v1/tasks/${taskId}/events`))
}

export function requeueTaskApi(taskId: number): Promise<TransferTaskDto> {
  return unwrapData(httpClient.post<ApiResponse<TransferTaskDto>>(`/v1/tasks/${taskId}/requeue`))
}
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/api/settings.ts`：

```ts
import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type {
  ChargingPolicyDto,
  SimulationSettingDto,
  UpdateChargingPolicyRequest,
  UpdateSimulationSettingRequest,
} from '@/types/wcs'

export function listChargingPoliciesApi(): Promise<ChargingPolicyDto[]> {
  return unwrapData(httpClient.get<ApiResponse<ChargingPolicyDto[]>>('/v1/settings/charging-policies'))
}

export function updateGlobalChargingPolicyApi(
  payload: UpdateChargingPolicyRequest,
): Promise<ChargingPolicyDto> {
  return unwrapData(
    httpClient.put<ApiResponse<ChargingPolicyDto>>('/v1/settings/charging-policy', payload),
  )
}

export function upsertDeviceChargingPolicyApi(
  deviceId: string,
  payload: UpdateChargingPolicyRequest,
): Promise<ChargingPolicyDto> {
  return unwrapData(
    httpClient.put<ApiResponse<ChargingPolicyDto>>(
      `/v1/settings/charging-policies/${encodeURIComponent(deviceId)}`,
      payload,
    ),
  )
}

export function getSimulationSettingApi(): Promise<SimulationSettingDto> {
  return unwrapData(httpClient.get<ApiResponse<SimulationSettingDto>>('/v1/settings/simulation'))
}

export function updateSimulationSettingApi(
  payload: UpdateSimulationSettingRequest,
): Promise<SimulationSettingDto> {
  return unwrapData(
    httpClient.put<ApiResponse<SimulationSettingDto>>('/v1/settings/simulation', payload),
  )
}
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/api/system.ts`：

```ts
import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type {
  CreateUserRequest,
  OperationLogDto,
  ResetUserPasswordRequest,
  RoleDto,
  UpdateUserRequest,
  UpdateUserRolesRequest,
  UserSummaryDto,
} from '@/types/system'

export function listUsersApi(): Promise<UserSummaryDto[]> {
  return unwrapData(httpClient.get<ApiResponse<UserSummaryDto[]>>('/v1/users'))
}

export function createUserApi(payload: CreateUserRequest): Promise<UserSummaryDto> {
  return unwrapData(httpClient.post<ApiResponse<UserSummaryDto>>('/v1/users', payload))
}

export function updateUserApi(id: string, payload: UpdateUserRequest): Promise<UserSummaryDto> {
  return unwrapData(
    httpClient.put<ApiResponse<UserSummaryDto>>(`/v1/users/${encodeURIComponent(id)}`, payload),
  )
}

export function updateUserRolesApi(
  id: string,
  payload: UpdateUserRolesRequest,
): Promise<UserSummaryDto> {
  return unwrapData(
    httpClient.put<ApiResponse<UserSummaryDto>>(`/v1/users/${encodeURIComponent(id)}/roles`, payload),
  )
}

export function resetUserPasswordApi(
  id: string,
  payload: ResetUserPasswordRequest,
): Promise<string> {
  return unwrapData(
    httpClient.put<ApiResponse<string>>(`/v1/users/${encodeURIComponent(id)}/password`, payload),
  )
}

export function listRolesApi(): Promise<RoleDto[]> {
  return unwrapData(httpClient.get<ApiResponse<RoleDto[]>>('/v1/roles'))
}

export function listOperationLogsApi(take = 100): Promise<OperationLogDto[]> {
  return unwrapData(
    httpClient.get<ApiResponse<OperationLogDto[]>>('/v1/operation-logs', { params: { take } }),
  )
}
```

- [ ] **Step 4: 运行测试与类型检查确认通过**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/api/__tests__/businessApis.spec.ts src/api/__tests__/wcsAndSystemApis.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }
```
Expected: PASS

- [ ] **Step 5: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/api/items.ts WcsDemoSolution/src/WcsDemo.Web/src/api/locations.ts WcsDemoSolution/src/WcsDemo.Web/src/api/inventory.ts WcsDemoSolution/src/WcsDemo.Web/src/api/orders.ts WcsDemoSolution/src/WcsDemo.Web/src/api/devices.ts WcsDemoSolution/src/WcsDemo.Web/src/api/tasks.ts WcsDemoSolution/src/WcsDemo.Web/src/api/settings.ts WcsDemoSolution/src/WcsDemo.Web/src/api/system.ts WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/businessApis.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/wcsAndSystemApis.spec.ts
git commit -m "feat(web): 补全 WMS、WCS、参数配置与系统管理模块化 API 客户端"
```

---

### Task 3: `useRealtime` 生命周期加固 + `useDeviceStore` 实时设备与告警仓库

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/composables/useRealtime.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/composables/useAuth.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/main.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/stores/devices.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/composables/__tests__/useRealtime.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/devices.spec.ts`

**Interfaces:**
- Consumes: `src/api/devices.ts`、`src/api/settings.ts`、`src/types/wcs.ts`、`src/types/realtime.ts`、`src/composables/useRealtime.ts`
- Produces:
  - `disconnectRealtime(): Promise<void>`（登出/401 时关闭并重置单例连接）
  - `MonitorAlertItem`: `{ id: string; level: 'info' | 'warning' | 'error'; title: string; detail: string; deviceId?: string; taskNo?: string; occurredAt: string }`
  - `useDeviceStore()`:
    - state: `devices`、`reservations`、`alerts`、`lowBatteryThreshold`、`waitingDeviceIds`、`loading`、`realtimeStatus`
    - getters: `shuttles`、`lifts`、`conveyors`、`onlineCount`、`faultCount`、`lowBatteryDevices`
    - actions: `loadDevices()`、`loadReservations()`、`loadLowBatteryThreshold()`、`startRealtime()`、`stopRealtime()`、`applyDeviceStatusChanged(ev)`、`clearFault(deviceId)`、`queryStatus(deviceId)`、`recordAlert(alert)`、`clearAlerts()`、`reset()`

- [ ] **Step 1: 编写失败测试（`useRealtime.spec.ts` 扩展 + `devices.spec.ts`）**

在 `WcsDemoSolution/src/WcsDemo.Web/src/composables/__tests__/useRealtime.spec.ts` 中扩展 `createFakeConnection` 使其支持触发 `onreconnecting` / `onreconnected` / `onclose`，并新增 2 个测试：

```ts
  it('正确响应重连中、重连成功与关闭状态回调', async () => {
    let onReconnectingCb: ((err?: Error) => void) | undefined
    let onReconnectedCb: ((id?: string) => void) | undefined
    let onCloseCb: ((err?: Error) => void) | undefined
    const fake = createFakeConnection()
    fake.onreconnecting = vi.fn((cb) => {
      onReconnectingCb = cb
    })
    fake.onreconnected = vi.fn((cb) => {
      onReconnectedCb = cb
    })
    fake.onclose = vi.fn((cb) => {
      onCloseCb = cb
    })

    const client = createRealtimeClient(() => fake)
    await client.connect()
    expect(client.status.value).toBe('connected')

    onReconnectingCb?.(new Error('network'))
    expect(client.status.value).toBe('reconnecting')

    onReconnectedCb?.('conn-2')
    expect(client.status.value).toBe('connected')

    onCloseCb?.()
    expect(client.status.value).toBe('disconnected')
  })

  it('connect 尚未完成时调用 disconnect 不会误将状态置回 connected', async () => {
    let resolveStart!: () => void
    const fake = createFakeConnection()
    fake.start = vi.fn(
      () =>
        new Promise<void>((resolve) => {
          resolveStart = resolve
        }),
    )

    const client = createRealtimeClient(() => fake)
    const connectPromise = client.connect()
    expect(client.status.value).toBe('connecting')

    await client.disconnect()
    expect(client.status.value).toBe('disconnected')

    resolveStart()
    await connectPromise
    expect(client.status.value).toBe('disconnected')
    expect(fake.stopMock).toHaveBeenCalled()
  })
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/devices.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { useDeviceStore } from '@/stores/devices'
import * as devicesApi from '@/api/devices'
import * as settingsApi from '@/api/settings'

vi.mock('@/api/devices', () => ({
  listDevicesApi: vi.fn(),
  listReservationsApi: vi.fn(),
  clearDeviceFaultApi: vi.fn(),
  queryDeviceStatusApi: vi.fn(),
}))

vi.mock('@/api/settings', () => ({
  listChargingPoliciesApi: vi.fn(),
}))

describe('useDeviceStore 实时设备与告警状态', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
  })

  it('加载设备快照后能增量合并 DeviceStatusChanged 并识别低电量与故障统计', async () => {
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 5101,
        isConnected: true,
        state: 'Idle',
        batteryLevel: 80,
        chargingState: 'NotCharging',
        row: 1,
        column: 1,
        layer: 1,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-11-30T10:00:00Z',
      },
      {
        deviceId: 'LIFT-01',
        kind: 'Lift',
        port: 5301,
        isConnected: true,
        state: 'Idle',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: 1,
        column: 2,
        layer: 1,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-11-30T10:00:00Z',
      },
    ])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([
      {
        id: 1,
        deviceId: null,
        lowBatteryThreshold: 20,
        criticalBatteryThreshold: 10,
        targetChargeLevel: 90,
        allowChargeDuringTask: false,
        chargeTaskPriority: 'High',
      },
    ])

    const store = useDeviceStore()
    await store.loadDevices()
    await store.loadLowBatteryThreshold()

    expect(store.shuttles).toHaveLength(1)
    expect(store.lifts).toHaveLength(1)
    expect(store.lowBatteryDevices).toHaveLength(0)

    store.applyDeviceStatusChanged({
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      state: 'Fault',
      batteryLevel: 15,
      chargingState: 'NotCharging',
      row: 1,
      column: 2,
      layer: 2,
      isLoaded: true,
      inHoist: true,
      hoistId: 'LIFT-01',
      updatedAt: '2026-11-30T10:01:00Z',
    })

    expect(store.faultCount).toBe(1)
    expect(store.lowBatteryDevices.map((d) => d.deviceId)).toEqual(['SHUTTLE-01'])
    expect(store.shuttles[0].isLoaded).toBe(true)
    expect(store.shuttles[0].inHoist).toBe(true)
    expect(store.shuttles[0].hoistId).toBe('LIFT-01')
  })

  it('告警流自动截断保留最新 50 条', () => {
    const store = useDeviceStore()
    for (let i = 1; i <= 55; i++) {
      store.recordAlert({
        level: 'warning',
        title: `告警-${i}`,
        detail: `详情-${i}`,
        occurredAt: `2026-11-30T10:00:${String(i % 60).padStart(2, '0')}Z`,
      })
    }
    expect(store.alerts).toHaveLength(50)
    expect(store.alerts[0].title).toBe('告警-55')
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/composables/__tests__/useRealtime.spec.ts src/stores/__tests__/devices.spec.ts
```
Expected: FAIL

- [ ] **Step 3: 升级 `useRealtime.ts`、`useAuth.ts`、`main.ts` 并创建 `src/stores/devices.ts`**

更新 `WcsDemoSolution/src/WcsDemo.Web/src/composables/useRealtime.ts`：

```ts
import { ref, type Ref } from 'vue'
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { useAuthStore } from '@/stores/auth'
import type { MonitorEventMap } from '@/types/realtime'

export type RealtimeStatus = 'disconnected' | 'connecting' | 'connected' | 'reconnecting'

export interface HubConnectionLike {
  start(): Promise<void>
  stop(): Promise<void>
  on(eventName: string, handler: (...args: unknown[]) => void): void
  off(eventName: string, handler: (...args: unknown[]) => void): void
  onreconnecting(callback: (error?: Error) => void): void
  onreconnected(callback: (connectionId?: string) => void): void
  onclose(callback: (error?: Error) => void): void
}

export interface RealtimeClient {
  status: Ref<RealtimeStatus>
  connect(): Promise<void>
  disconnect(): Promise<void>
  on<K extends keyof MonitorEventMap>(
    event: K,
    handler: (payload: MonitorEventMap[K]) => void,
  ): () => void
}

export function createRealtimeClient(connectionFactory: () => HubConnectionLike): RealtimeClient {
  const status = ref<RealtimeStatus>('disconnected')
  let connection: HubConnectionLike | null = null
  let epoch = 0
  const handlers = new Map<string, Set<(payload: unknown) => void>>()

  function ensureConnection(): HubConnectionLike {
    if (connection) return connection
    const conn = connectionFactory()
    const capturedConn = conn
    conn.onreconnecting(() => {
      if (connection === capturedConn) {
        status.value = 'reconnecting'
      }
    })
    conn.onreconnected(() => {
      if (connection === capturedConn) {
        status.value = 'connected'
      }
    })
    conn.onclose(() => {
      if (connection === capturedConn) {
        status.value = 'disconnected'
      }
    })

    for (const [event, set] of handlers.entries()) {
      for (const fn of set) {
        conn.on(event, fn)
      }
    }
    connection = conn
    return conn
  }

  async function connect(): Promise<void> {
    if (status.value === 'connected' || status.value === 'connecting') return
    const currentEpoch = ++epoch
    status.value = 'connecting'
    const conn = ensureConnection()
    try {
      await conn.start()
      if (currentEpoch !== epoch || connection !== conn) {
        await conn.stop().catch(() => {})
        status.value = 'disconnected'
        return
      }
      status.value = 'connected'
    } catch (err) {
      if (currentEpoch === epoch) {
        status.value = 'disconnected'
      }
      throw err
    }
  }

  async function disconnect(): Promise<void> {
    epoch++
    if (!connection) {
      status.value = 'disconnected'
      return
    }
    const target = connection
    connection = null
    status.value = 'disconnected'
    try {
      await target.stop()
    } finally {
      if (!connection) {
        status.value = 'disconnected'
      }
    }
  }

  function on<K extends keyof MonitorEventMap>(
    event: K,
    handler: (payload: MonitorEventMap[K]) => void,
  ): () => void {
    const key = String(event)
    const wrapped = handler as unknown as (payload: unknown) => void
    if (!handlers.has(key)) {
      handlers.set(key, new Set())
    }
    handlers.get(key)!.add(wrapped)
    connection?.on(key, wrapped)

    return () => {
      handlers.get(key)?.delete(wrapped)
      connection?.off(key, wrapped)
    }
  }

  return {
    status,
    connect,
    disconnect,
    on,
  }
}

let singletonClient: RealtimeClient | null = null

export function useRealtime(): RealtimeClient {
  if (!singletonClient) {
    singletonClient = createRealtimeClient(() => {
      const authStore = useAuthStore()
      return new HubConnectionBuilder()
        .withUrl('/hubs/monitor', {
          accessTokenFactory: () => authStore.token ?? '',
        })
        .withAutomaticReconnect([0, 2000, 5000, 10000])
        .configureLogging(LogLevel.Warning)
        .build() as unknown as HubConnectionLike
    })
  }
  return singletonClient
}

/** 登出或 401 失效时关闭并重置 SignalR 单例，避免跨账号复用旧 Token 连接 */
export async function disconnectRealtime(): Promise<void> {
  if (!singletonClient) return
  const current = singletonClient
  singletonClient = null
  await current.disconnect().catch(() => {})
}
```

更新 `WcsDemoSolution/src/WcsDemo.Web/src/composables/useAuth.ts`：在 `logoutAndRedirect` 中调用 `await disconnectRealtime()`：

```ts
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { disconnectRealtime } from '@/composables/useRealtime'
import type { UserRole } from '@/types/auth'

export function useAuth() {
  const authStore = useAuthStore()
  const router = useRouter()

  const userName = computed(() => authStore.user?.userName ?? '')
  const displayName = computed(() => authStore.user?.displayName || authStore.user?.userName || '')
  const primaryRole = computed<UserRole | ''>(() => authStore.roles[0] ?? '')

  async function logoutAndRedirect(): Promise<void> {
    authStore.logout()
    await disconnectRealtime()
    await router.push({ name: 'Login' })
  }

  return {
    authStore,
    userName,
    displayName,
    primaryRole,
    isAuthenticated: computed(() => authStore.isAuthenticated),
    isAdmin: computed(() => authStore.isAdmin),
    isOperatorOrAbove: computed(() => authStore.isOperatorOrAbove),
    hasAnyRole: (roles?: readonly UserRole[]) => authStore.hasAnyRole(roles),
    logoutAndRedirect,
  }
}
```

更新 `WcsDemoSolution/src/WcsDemo.Web/src/main.ts`：在 `onUnauthorized` 回调中追加 `void disconnectRealtime()`。

创建 `WcsDemoSolution/src/WcsDemo.Web/src/stores/devices.ts`：

```ts
import { computed, ref } from 'vue'
import { defineStore } from 'pinia'
import {
  clearDeviceFaultApi,
  listDevicesApi,
  listReservationsApi,
  queryDeviceStatusApi,
} from '@/api/devices'
import { listChargingPoliciesApi } from '@/api/settings'
import { useRealtime, type RealtimeStatus } from '@/composables/useRealtime'
import type { DeviceStatusChangedEvent } from '@/types/realtime'
import type { DeviceViewDto, ReservationViewDto } from '@/types/wcs'

export interface MonitorAlertItem {
  id: string
  level: 'info' | 'warning' | 'error'
  title: string
  detail: string
  deviceId?: string
  taskNo?: string
  occurredAt: string
}

const MAX_ALERTS = 50
let alertSeq = 0

export const useDeviceStore = defineStore('devices', () => {
  const devices = ref<DeviceViewDto[]>([])
  const reservations = ref<ReservationViewDto[]>([])
  const alerts = ref<MonitorAlertItem[]>([])
  const lowBatteryThreshold = ref(20)
  const waitingDeviceIds = ref<Set<string>>(new Set())
  const loading = ref(false)
  const realtimeStatus = ref<RealtimeStatus>('disconnected')

  let activeSubscribers = 0
  let unsubs: Array<() => void> = []

  const shuttles = computed(() => devices.value.filter((d) => d.kind === 'Shuttle'))
  const lifts = computed(() => devices.value.filter((d) => d.kind === 'Lift'))
  const conveyors = computed(() => devices.value.filter((d) => d.kind === 'Conveyor'))
  const onlineCount = computed(() => devices.value.filter((d) => d.isConnected).length)
  const faultCount = computed(() => devices.value.filter((d) => d.state === 'Fault').length)
  const lowBatteryDevices = computed(() =>
    devices.value.filter(
      (d) =>
        d.kind === 'Shuttle' &&
        d.batteryLevel !== null &&
        d.batteryLevel <= lowBatteryThreshold.value,
    ),
  )

  async function loadDevices(): Promise<void> {
    loading.value = true
    try {
      devices.value = await listDevicesApi()
    } finally {
      loading.value = false
    }
  }

  async function loadReservations(): Promise<void> {
    reservations.value = await listReservationsApi()
  }

  async function loadLowBatteryThreshold(): Promise<void> {
    try {
      const policies = await listChargingPoliciesApi()
      const globalPolicy = policies.find((p) => !p.deviceId)
      if (globalPolicy) {
        lowBatteryThreshold.value = globalPolicy.lowBatteryThreshold
      }
    } catch {
      // 读取失败保留默认阈值 20%
    }
  }

  function recordAlert(input: Omit<MonitorAlertItem, 'id'>): void {
    const item: MonitorAlertItem = {
      ...input,
      id: `alert-${++alertSeq}-${Date.now()}`,
    }
    alerts.value = [item, ...alerts.value].slice(0, MAX_ALERTS)
  }

  function clearAlerts(): void {
    alerts.value = []
    waitingDeviceIds.value = new Set()
  }

  function applyDeviceStatusChanged(ev: DeviceStatusChangedEvent): void {
    const idx = devices.value.findIndex((d) => d.deviceId === ev.deviceId)
    const isConnected = ev.state !== 'Offline'
    if (idx >= 0) {
      const prev = devices.value[idx]
      const updated: DeviceViewDto = {
        ...prev,
        kind: ev.kind,
        isConnected,
        state: ev.state,
        batteryLevel: ev.batteryLevel,
        chargingState: ev.chargingState,
        row: ev.row,
        column: ev.column,
        layer: ev.layer,
        isLoaded: ev.isLoaded,
        inHoist: ev.inHoist,
        hoistId: ev.hoistId,
        updatedAt: ev.updatedAt,
      }
      devices.value = [
        ...devices.value.slice(0, idx),
        updated,
        ...devices.value.slice(idx + 1),
      ]
    } else {
      devices.value = [
        ...devices.value,
        {
          deviceId: ev.deviceId,
          kind: ev.kind,
          port: 0,
          isConnected,
          state: ev.state,
          batteryLevel: ev.batteryLevel,
          chargingState: ev.chargingState,
          row: ev.row,
          column: ev.column,
          layer: ev.layer,
          isLoaded: ev.isLoaded,
          inHoist: ev.inHoist,
          hoistId: ev.hoistId,
          updatedAt: ev.updatedAt,
        },
      ]
    }

    if (ev.state !== 'Busy') {
      const nextWaiting = new Set(waitingDeviceIds.value)
      if (nextWaiting.delete(ev.deviceId)) {
        waitingDeviceIds.value = nextWaiting
      }
    }

    if (ev.state === 'Fault') {
      recordAlert({
        level: 'error',
        title: `设备故障：${ev.deviceId}`,
        detail: `设备进入 Fault 状态，请前往设备管理清障复位`,
        deviceId: ev.deviceId,
        occurredAt: ev.updatedAt,
      })
    } else if (
      ev.kind === 'Shuttle' &&
      ev.batteryLevel !== null &&
      ev.batteryLevel <= lowBatteryThreshold.value &&
      ev.chargingState !== 'Charging'
    ) {
      recordAlert({
        level: 'warning',
        title: `低电量预警：${ev.deviceId}`,
        detail: `当前电量 ${ev.batteryLevel.toFixed(1)}%（阈值 ${lowBatteryThreshold.value}%）`,
        deviceId: ev.deviceId,
        occurredAt: ev.updatedAt,
      })
    }
  }

  async function startRealtime(): Promise<void> {
    activeSubscribers++
    const realtime = useRealtime()
    realtimeStatus.value = realtime.status.value

    if (unsubs.length === 0) {
      unsubs = [
        realtime.on('DeviceStatusChanged', (ev) => {
          applyDeviceStatusChanged(ev)
        }),
        realtime.on('TaskWaiting', (ev) => {
          const next = new Set(waitingDeviceIds.value)
          next.add(ev.deviceId)
          waitingDeviceIds.value = next
          recordAlert({
            level: 'warning',
            title: `等待预约：${ev.taskNo}`,
            detail: `${ev.deviceId} 等待资源 ${ev.resourceKey} 已 ${ev.waitedSeconds}s`,
            deviceId: ev.deviceId,
            taskNo: ev.taskNo,
            occurredAt: ev.occurredAt,
          })
        }),
        realtime.on('TaskRerouted', (ev) => {
          const next = new Set(waitingDeviceIds.value)
          if (ev.succeeded) next.delete(ev.deviceId)
          waitingDeviceIds.value = next
          recordAlert({
            level: ev.succeeded ? 'info' : 'error',
            title: ev.succeeded ? `超时改道成功：${ev.taskNo}` : `改道失败告警：${ev.taskNo}`,
            detail: `${ev.deviceId} 第 ${ev.rerouteCount} 次改道：${ev.detail}`,
            deviceId: ev.deviceId,
            taskNo: ev.taskNo,
            occurredAt: ev.occurredAt,
          })
        }),
        realtime.on('TaskFailed', (ev) => {
          recordAlert({
            level: 'error',
            title: `任务失败：${ev.taskNo}`,
            detail: `错误码：${ev.errorCode || 'UNKNOWN'}`,
            taskNo: ev.taskNo,
            occurredAt: ev.occurredAt,
          })
        }),
        realtime.on('RelocationCreated', (ev) => {
          recordAlert({
            level: 'info',
            title: `${ev.taskType === 'Restore' ? '恢复任务创建' : '清障任务创建'}：${ev.childTaskNo}`,
            detail: `${ev.sourceCode} → ${ev.targetCode}（父任务 #${ev.parentTaskId}）`,
            taskNo: ev.childTaskNo,
            occurredAt: ev.occurredAt,
          })
        }),
      ]
    }

    try {
      await realtime.connect()
    } catch {
      // 网络断开时由 SignalR 自动重连或用户手动刷新兜底
    } finally {
      realtimeStatus.value = realtime.status.value
    }
  }

  function stopRealtime(): void {
    activeSubscribers = Math.max(0, activeSubscribers - 1)
    if (activeSubscribers === 0) {
      for (const off of unsubs) off()
      unsubs = []
    }
  }

  async function clearFault(deviceId: string): Promise<string> {
    const msg = await clearDeviceFaultApi(deviceId)
    await loadDevices()
    return msg
  }

  async function queryStatus(deviceId: string): Promise<string> {
    const msg = await queryDeviceStatusApi(deviceId)
    await loadDevices()
    return msg
  }

  function reset(): void {
    for (const off of unsubs) off()
    unsubs = []
    activeSubscribers = 0
    devices.value = []
    reservations.value = []
    alerts.value = []
    waitingDeviceIds.value = new Set()
    realtimeStatus.value = 'disconnected'
  }

  return {
    devices,
    reservations,
    alerts,
    lowBatteryThreshold,
    waitingDeviceIds,
    loading,
    realtimeStatus,
    shuttles,
    lifts,
    conveyors,
    onlineCount,
    faultCount,
    lowBatteryDevices,
    loadDevices,
    loadReservations,
    loadLowBatteryThreshold,
    startRealtime,
    stopRealtime,
    applyDeviceStatusChanged,
    clearFault,
    queryStatus,
    recordAlert,
    clearAlerts,
    reset,
  }
})
```

- [ ] **Step 4: 运行测试与类型检查确认通过**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/composables/__tests__/useRealtime.spec.ts src/stores/__tests__/devices.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }
```
Expected: PASS

- [ ] **Step 5: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/composables/useRealtime.ts WcsDemoSolution/src/WcsDemo.Web/src/composables/useAuth.ts WcsDemoSolution/src/WcsDemo.Web/src/main.ts WcsDemoSolution/src/WcsDemo.Web/src/stores/devices.ts WcsDemoSolution/src/WcsDemo.Web/src/composables/__tests__/useRealtime.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/devices.spec.ts
git commit -m "feat(web): 加固 SignalR 重连与登出清理并新增实时设备状态仓库"
```

---

### Task 4: 复用画布 `WarehouseCanvas` 监控模式增强与阶段 6 防御修复

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/types.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/renderer.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/renderer.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts`

**Interfaces:**
- Consumes: `src/types/layout.ts`、`src/types/realtime.ts`、`src/components/warehouse-canvas/geometry.ts`
- Produces:
  - 扩展 `CanvasLocationOverlay`: 新增可选 `bufferOccupiedCount?: number`
  - 扩展 `CanvasLiveDevice`: 新增可选 `chargingState?: DeviceChargingState`、`isLowBattery?: boolean`、`isWaitingAlert?: boolean`、`hoistLayer?: number | null`
  - 扩展 `CanvasReservationOverlay`: `kind: 'Physical' | 'Window' | 'Exclusive'`
  - `WarehouseKonvaRenderer` 监控增强：
    - `renderGrid` 增加 `cell.layer === state.layer` 防御过滤
    - 缓冲位暂存件数徽标、充电桩充电高亮环
    - 提升机轿厢当前层 `L{n}` 标识（当轿厢位于当前查看层时绿框高亮）
    - 穿梭车低电量/等待超时告警外圈高亮、位置切换平滑 `Konva.Tween` 动画（jsdom 环境自动安全降级）
    - 预约路径支持 `Physical`（红实线）、`Window`（橙虚线）、`Exclusive`（紫点划线）
  - `WarehouseCanvas.vue`：`watch` 增加 `props.mode`；`handleDrop` 增加 `DeviceKind` 白名单校验；监控模式下展示状态色块图例。

- [ ] **Step 1: 编写失败测试（`renderer.spec.ts` 与 `WarehouseCanvas.spec.ts` 扩展）**

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/renderer.spec.ts` 追加测试：

```ts
  it('renderGrid 仅绘制当前 layer 的网格单元（防御性过滤）', () => {
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice: vi.fn(),
    })
    const state = createBaseState({
      layer: 1,
      cells: [
        { layer: 1, row: 1, column: 1, kind: 'Aisle', connectivity: GRID_DIR.None },
        { layer: 2, row: 1, column: 2, kind: 'Location', connectivity: GRID_DIR.None },
      ],
    })
    renderer.render(state)
    const gridLayer = renderer.getStage().getLayers()[0]
    const texts = gridLayer
      .find('Text')
      .map((n) => (n as Konva.Text).text())
    expect(texts).toContain('1-1')
    expect(texts).not.toContain('1-2')
    renderer.destroy()
  })

  it('监控模式渲染告警光圈、提升机当前层徽标、缓冲位暂存数与 Exclusive 预约框', () => {
    const renderer = new WarehouseKonvaRenderer(host, 800, 600, {
      onSelectDevice: vi.fn(),
      onMoveDevice: vi.fn(),
    })
    renderer.render(
      createBaseState({
        mode: 'monitor',
        layer: 2,
        cells: [
          { layer: 2, row: 1, column: 1, kind: 'Buffer', connectivity: GRID_DIR.East },
          { layer: 2, row: 1, column: 2, kind: 'HoistAccess', connectivity: GRID_DIR.West },
        ],
        locationOverlays: [{ row: 1, column: 1, status: 'Occupied', bufferOccupiedCount: 1 }],
        reservations: [{ row: 1, column: 2, deviceId: 'LIFT-01', kind: 'Exclusive' }],
        showReservations: true,
        liveDevices: [
          {
            deviceId: 'SHUTTLE-01',
            kind: 'Shuttle',
            state: 'Busy',
            row: 1,
            column: 1,
            layer: 2,
            batteryLevel: 14,
            chargingState: 'NotCharging',
            isLoaded: true,
            inHoist: false,
            hoistId: null,
            isLowBattery: true,
            isWaitingAlert: true,
          },
          {
            deviceId: 'LIFT-01',
            kind: 'Lift',
            state: 'Busy',
            row: 1,
            column: 2,
            layer: 2,
            batteryLevel: null,
            isLoaded: false,
            inHoist: false,
            hoistId: null,
            hoistLayer: 2,
          },
        ],
      }),
    )

    const overlayLayer = renderer.getStage().getLayers()[1]
    const deviceLayer = renderer.getStage().getLayers()[2]
    expect(overlayLayer.find('.buffer-badge').length).toBeGreaterThan(0)
    expect(deviceLayer.find('.alert-halo').length).toBeGreaterThan(0)
    expect(deviceLayer.find('.lift-layer-badge').length).toBeGreaterThan(0)
    renderer.destroy()
  })
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts` 追加测试：

```ts
  it('handleDrop 忽略非法设备类型并仅接受 Shuttle/Conveyor/Lift 白名单', async () => {
    const layout = createStarterLayout()
    const wrapper = mount(WarehouseCanvas, {
      props: {
        mode: 'editor',
        rows: layout.rows,
        columns: layout.columns,
        layer: 1,
        cells: layout.cells.filter((c) => c.layer === 1),
        devices: layout.devices,
      },
      global: { plugins: [ElementPlus] },
    })

    const stage = wrapper.get('.canvas-stage')
    vi.spyOn(stage.element, 'getBoundingClientRect').mockReturnValue({
      left: 0,
      top: 0,
      width: 800,
      height: 540,
      right: 800,
      bottom: 540,
      x: 0,
      y: 0,
      toJSON: () => ({}),
    })
    const r1c1 = cellRect(1, 1)
    const pt = worldToClient(r1c1.x + r1c1.width / 2, r1c1.y + r1c1.height / 2, layout.rows, layout.columns)

    await stage.trigger('drop', {
      ...pt,
      dataTransfer: { getData: () => 'InvalidKind' },
    })
    expect(wrapper.emitted('drop-new-device')).toBeUndefined()

    await stage.trigger('drop', {
      ...pt,
      dataTransfer: { getData: () => 'Shuttle' },
    })
    expect(wrapper.emitted('drop-new-device')?.[0]).toEqual([{ kind: 'Shuttle', row: 1, column: 1 }])
  })
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/components/warehouse-canvas/__tests__/renderer.spec.ts src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts
```
Expected: FAIL

- [ ] **Step 3: 更新 `types.ts`、`renderer.ts` 与 `WarehouseCanvas.vue`**

更新 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/types.ts` 中三个叠加接口：

```ts
import type { DeviceKind, GridCellKind, LayoutCellModel, LayoutDeviceModel } from '@/types/layout'
import type { DeviceChargingState, DeviceRunState } from '@/types/realtime'
import type { EditorTool, SelectedCellCoord } from '@/stores/layout'

export interface CanvasLocationOverlay {
  row: number
  column: number
  status: 'Free' | 'Occupied' | 'Locked' | 'Reserved' | 'Disabled'
  containerBarcode?: string
  bufferOccupiedCount?: number
}

export interface CanvasLiveDevice {
  deviceId: string
  kind: DeviceKind
  state: DeviceRunState
  row: number
  column: number
  layer: number
  batteryLevel: number | null
  chargingState?: DeviceChargingState
  isLoaded: boolean
  inHoist: boolean
  hoistId: string | null
  hoistLayer?: number | null
  isLowBattery?: boolean
  isWaitingAlert?: boolean
}

export interface CanvasReservationOverlay {
  row: number
  column: number
  deviceId: string
  kind: 'Physical' | 'Window' | 'Exclusive'
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/renderer.ts` 中做四处定点增强：
1. 在类字段增加 `private readonly lastDeviceCoords = new Map<string, { x: number; y: number; layer: number }>()` 与 `private activeTweens: Konva.Tween[] = []`。
2. 在 `renderGrid(state)` 开头过滤 `const layerCells = state.cells.filter((c) => c.layer === state.layer)`，后续所有 `cellMap`、格单元与联通线均遍历 `layerCells`。
3. 在 `renderOverlays(state)` 中：
   - 对 `ov.bufferOccupiedCount && ov.bufferOccupiedCount > 0` 绘制 `.buffer-badge` 橙色角标（显示 `暂存 ${ov.bufferOccupiedCount}`）。
   - 对 `state.showReservations` 的 `res.kind` 映射边框色：`Physical` → `#dc2626`、`Window` → `#f97316`（`dash: [6, 3]`）、`Exclusive` → `#7c3aed`（`dash: [3, 3]`）。
4. 在 `renderDevices(state)` 中：
   - 清理 `this.activeTweens.forEach((t) => t.destroy()); this.activeTweens = []`。
   - 映射 `liveDevices` 时保留 `chargingState`、`hoistLayer`、`isLowBattery`、`isWaitingAlert`。
   - 若 `dev.isLowBattery || dev.isWaitingAlert || dev.isFault`，绘制 `name: 'alert-halo'` 红色虚线外圈（`radius: 26`, `stroke: '#ef4444'`, `dash: [4, 3]`）。
   - 若 `dev.kind === 'Shuttle' && dev.chargingState === 'Charging'`，绘制绿色充电光圈（`radius: 25`, `stroke: '#10b981'`）。
   - 若 `dev.kind === 'Lift'`，根据 `dev.hoistLayer` 绘制 `name: 'lift-layer-badge'` 徽标（显示 `L${dev.hoistLayer}`，位于当前层时绿底 `#10b981`，否则灰底 `#475569`）。
   - 在监控模式下，若 `lastDeviceCoords` 中存在同层上一次坐标且与 `(cx, cy)` 不同，先将 `group.position({ x: prev.x, y: prev.y })`，若支持 `requestAnimationFrame` 则创建 `new Konva.Tween({ node: group, x: cx, y: cy, duration: 0.35, easing: Konva.Easings.EaseInOut })` 并调用 `tween.play()` 推入 `activeTweens`；记录本次 `lastDeviceCoords.set(dev.deviceId, { x: cx, y: cy, layer: state.layer })`。在 `destroy()` 中同步销毁所有 `activeTweens`。

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue` 中：
1. 定义 `const VALID_DEVICE_KINDS = new Set<DeviceKind>(['Shuttle', 'Conveyor', 'Lift'])`，在 `handleDrop` 中校验 `if (!VALID_DEVICE_KINDS.has(kind as DeviceKind)) return`。
2. 在 `watch(() => [...], () => redraw(), { deep: true })` 的依赖数组首位补充 `props.mode`。
3. 在 `.canvas-legend` 模板中，当 `props.mode === 'monitor'` 时额外显示监控状态图例（占用蓝 / 锁定橙 / 预留紫 / 载货黄 / 轿厢紫 / 预约红橙）。

- [ ] **Step 4: 运行测试与类型检查确认通过**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/components/warehouse-canvas/__tests__/renderer.spec.ts src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }
```
Expected: PASS

- [ ] **Step 5: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/types.ts WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/renderer.ts WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/renderer.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts
git commit -m "feat(web): 增强 WarehouseCanvas 监控渲染动画告警与阶段 6 防御修复"
```

---

### Task 5: 实时监控大屏（`LiveMonitorView`）

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LiveMonitorView.spec.ts`

**Interfaces:**
- Consumes:
  - `src/api/layouts.ts`（`getCurrentLayoutApi`）
  - `src/api/locations.ts`（`listLocationsApi`）
  - `src/api/inventory.ts`（`listContainersApi`）
  - `src/stores/devices.ts`（`useDeviceStore`）
  - `src/composables/useRealtime.ts`（`useRealtime`）
  - `src/composables/useAuth.ts`（`useAuth`）
  - `src/utils/formatters.ts`（`parseReservationResourceKey`、`formatDeviceLocation`、`formatDateTime`、`DEVICE_STATE_META`、`LOCATION_STATUS_META`）
  - `src/components/warehouse-canvas/WarehouseCanvas.vue`（`mode="monitor"`）
- Produces: `LiveMonitorView.vue`（挂载于 `/warehouse/monitor`）

- [ ] **Step 1: 编写 `LiveMonitorView.spec.ts` 失败测试**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LiveMonitorView.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus from 'element-plus'
import LiveMonitorView from '@/views/LiveMonitorView.vue'
import { createStarterLayout } from '@/utils/layoutTemplates'
import { ApiError } from '@/types/api'
import * as layoutsApi from '@/api/layouts'
import * as locationsApi from '@/api/locations'
import * as inventoryApi from '@/api/inventory'
import * as devicesApi from '@/api/devices'
import * as settingsApi from '@/api/settings'

vi.mock('@/api/layouts', () => ({ getCurrentLayoutApi: vi.fn() }))
vi.mock('@/api/locations', () => ({ listLocationsApi: vi.fn() }))
vi.mock('@/api/inventory', () => ({ listContainersApi: vi.fn() }))
vi.mock('@/api/devices', () => ({
  listDevicesApi: vi.fn(),
  listReservationsApi: vi.fn(),
  clearDeviceFaultApi: vi.fn(),
  queryDeviceStatusApi: vi.fn(),
}))
vi.mock('@/api/settings', () => ({ listChargingPoliciesApi: vi.fn() }))
vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: { value: 'connected' },
    connect: vi.fn().mockResolvedValue(undefined),
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: vi.fn(() => vi.fn()),
  }),
}))

function createTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/warehouse/monitor', name: 'LiveMonitor', component: LiveMonitorView },
      { path: '/warehouse/modeler', name: 'LayoutModeler', component: { template: '<div />' } },
      { path: '/operations/tasks', name: 'Tasks', component: { template: '<div />' } },
    ],
  })
}

describe('LiveMonitorView 实时监控大屏', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
  })

  it('已发布布局时渲染楼层切换、预约调试开关与实时设备面板', async () => {
    const starter = createStarterLayout()
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...starter,
      warehouseId: 1,
      currentVersionNumber: 3,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 1, code: 'R1-C01-L1', row: 1, column: 1, layer: 1, status: 'Occupied' },
    ])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([
      {
        id: 10,
        barcode: 'CNT-001',
        itemId: 1,
        sku: 'SKU-A',
        itemName: '测试物料',
        quantity: 5,
        status: 'InStock',
        locationId: 1,
        locationCode: 'R1-C01-L1',
        row: 1,
        column: 1,
        layer: 1,
        stagingBufferId: null,
        originalLocationId: null,
        stagedByTaskId: null,
      },
    ])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 5101,
        isConnected: true,
        state: 'Busy',
        batteryLevel: 18,
        chargingState: 'NotCharging',
        row: 2,
        column: 2,
        layer: 1,
        isLoaded: true,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-11-30T10:05:00Z',
      },
    ])
    vi.mocked(devicesApi.listReservationsApi).mockResolvedValue([
      {
        resourceKey: 'Cell(1,2,3)',
        resourceType: 'Cell',
        deviceId: 'SHUTTLE-01',
        taskId: 1,
        kind: 'Window',
        direction: 'East',
        acquiredAt: '2026-11-30T10:05:00Z',
      },
    ])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/warehouse/monitor')
    await router.isReady()

    const wrapper = mount(LiveMonitorView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('v3')
    expect(wrapper.text()).toContain('SHUTTLE-01')
    expect(wrapper.text()).toContain('载货')
    expect(wrapper.text()).toContain('显示预约路径')
  })

  it('未发布布局（404）时优雅展示空状态引导前往建模器', async () => {
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockRejectedValue(new ApiError(404, '未发布布局'))
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([])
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

    expect(wrapper.text()).toContain('尚未发布仓库布局')
    expect(wrapper.text()).toContain('前往仓库建模器')
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/LiveMonitorView.spec.ts
```
Expected: FAIL

- [ ] **Step 3: 实现 `LiveMonitorView.vue`**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue`：

```vue
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Refresh } from '@element-plus/icons-vue'
import { getCurrentLayoutApi } from '@/api/layouts'
import { listLocationsApi } from '@/api/locations'
import { listContainersApi } from '@/api/inventory'
import { useDeviceStore } from '@/stores/devices'
import { useRealtime } from '@/composables/useRealtime'
import { useAuth } from '@/composables/useAuth'
import WarehouseCanvas from '@/components/warehouse-canvas/WarehouseCanvas.vue'
import type {
  CanvasLiveDevice,
  CanvasLocationOverlay,
  CanvasReservationOverlay,
} from '@/components/warehouse-canvas/types'
import { ApiError } from '@/types/api'
import type { PublishedLayoutModel } from '@/types/layout'
import type { ContainerViewDto, LocationDto } from '@/types/wms'
import type { SelectedCellCoord } from '@/stores/layout'
import {
  DEVICE_KIND_LABELS,
  DEVICE_STATE_META,
  LOCATION_STATUS_META,
  formatDateTime,
  formatDeviceLocation,
  parseReservationResourceKey,
} from '@/utils/formatters'

const router = useRouter()
const deviceStore = useDeviceStore()
const realtime = useRealtime()
const { isOperatorOrAbove } = useAuth()

const layout = ref<PublishedLayoutModel | null>(null)
const layoutNotPublished = ref(false)
const loading = ref(false)
const currentLayer = ref(1)
const showReservations = ref(true)
const locations = ref<LocationDto[]>([])
const containers = ref<ContainerViewDto[]>([])
const selectedCell = ref<SelectedCellCoord | null>(null)
const selectedDeviceId = ref<string | null>(null)

let extraUnsubs: Array<() => void> = []
let refreshTimer: ReturnType<typeof setInterval> | null = null

const currentLayerCells = computed(() => {
  if (!layout.value) return []
  return layout.value.cells.filter((c) => c.layer === currentLayer.value)
})

const locationOverlays = computed<CanvasLocationOverlay[]>(() => {
  const overlays: CanvasLocationOverlay[] = []
  const containerByLocId = new Map<number, ContainerViewDto>()
  const stagedByBufferCount = new Map<number, number>()

  for (const c of containers.value) {
    if (c.locationId != null) containerByLocId.set(c.locationId, c)
    if (c.status === 'Staged' && c.stagingBufferId != null) {
      stagedByBufferCount.set(c.stagingBufferId, (stagedByBufferCount.get(c.stagingBufferId) ?? 0) + 1)
    }
  }

  for (const loc of locations.value) {
    if (loc.layer !== currentLayer.value) continue
    overlays.push({
      row: loc.row,
      column: loc.column,
      status: loc.status,
      containerBarcode: containerByLocId.get(loc.id)?.barcode,
    })
  }

  // 缓冲位暂存计数提示（按本层缓冲位顺序映射提示）
  if (layout.value && stagedByBufferCount.size > 0) {
    const layerBuffers = layout.value.buffers.filter((b) => b.layer === currentLayer.value)
    const totalStaged = Array.from(stagedByBufferCount.values()).reduce((sum, n) => sum + n, 0)
    if (layerBuffers.length > 0 && totalStaged > 0) {
      overlays.push({
        row: layerBuffers[0].row,
        column: layerBuffers[0].column,
        status: 'Reserved',
        bufferOccupiedCount: totalStaged,
      })
    }
  }

  return overlays
})

const liveDevices = computed<CanvasLiveDevice[]>(() => {
  if (!layout.value) return []
  const layoutDeviceById = new Map(layout.value.devices.map((d) => [d.deviceId, d]))
  return deviceStore.devices.map((d) => {
    const spec = layoutDeviceById.get(d.deviceId)
    const isLow =
      d.kind === 'Shuttle' &&
      d.batteryLevel !== null &&
      d.batteryLevel <= deviceStore.lowBatteryThreshold
    return {
      deviceId: d.deviceId,
      kind: d.kind,
      state: d.state,
      row: d.row ?? spec?.row ?? 1,
      column: d.column ?? spec?.column ?? 1,
      layer: d.layer ?? spec?.layer ?? 1,
      batteryLevel: d.batteryLevel,
      chargingState: d.chargingState,
      isLoaded: d.isLoaded,
      inHoist: d.inHoist,
      hoistId: d.hoistId,
      hoistLayer: d.kind === 'Lift' ? (d.layer ?? 1) : null,
      isLowBattery: isLow,
      isWaitingAlert: deviceStore.waitingDeviceIds.has(d.deviceId),
    }
  })
})

const currentLayerReservations = computed<CanvasReservationOverlay[]>(() => {
  if (!layout.value) return []
  const list: CanvasReservationOverlay[] = []
  for (const res of deviceStore.reservations) {
    const parsed = parseReservationResourceKey(res.resourceKey)
    if (!parsed) continue
    if ((parsed.type === 'Cell' || parsed.type === 'Buffer') && parsed.layer === currentLayer.value) {
      list.push({
        row: parsed.row,
        column: parsed.column,
        deviceId: res.deviceId,
        kind: res.kind,
      })
    } else if (parsed.type === 'ChargingStation' && parsed.layer === currentLayer.value) {
      const station = layout.value.chargingStations.find((s) => s.layer === currentLayer.value)
      if (station) {
        list.push({
          row: station.row,
          column: station.column,
          deviceId: res.deviceId,
          kind: 'Exclusive',
        })
      }
    } else if (parsed.type === 'HoistAccess' && parsed.layer === currentLayer.value) {
      const lift = layout.value.devices.find(
        (d) => d.kind === 'Lift' && d.deviceId.toUpperCase() === parsed.hoistId.toUpperCase(),
      )
      if (lift) {
        list.push({
          row: lift.row,
          column: lift.column,
          deviceId: res.deviceId,
          kind: 'Exclusive',
        })
      }
    }
  }
  return list
})

const selectedDevice = computed(() =>
  selectedDeviceId.value
    ? deviceStore.devices.find((d) => d.deviceId === selectedDeviceId.value) ?? null
    : null,
)

const selectedLocation = computed(() => {
  if (!selectedCell.value) return null
  return (
    locations.value.find(
      (l) =>
        l.layer === selectedCell.value!.layer &&
        l.row === selectedCell.value!.row &&
        l.column === selectedCell.value!.column,
    ) ?? null
  )
})

const selectedContainer = computed(() => {
  if (!selectedLocation.value) return null
  return containers.value.find((c) => c.locationId === selectedLocation.value!.id) ?? null
})

const realtimeTag = computed(() => {
  const s = realtime.status.value
  if (s === 'connected') return { label: '实时推送已连接', type: 'success' as const }
  if (s === 'reconnecting' || s === 'connecting') return { label: '连接中...', type: 'warning' as const }
  return { label: '实时未连接', type: 'info' as const }
})

function shuttlesOnLayer(layer: number): number {
  return deviceStore.shuttles.filter((d) => d.layer === layer).length
}

function liftsAtLayer(layer: number): string[] {
  return deviceStore.lifts.filter((d) => d.layer === layer).map((d) => d.deviceId)
}

async function refreshSnapshot(): Promise<void> {
  loading.value = true
  try {
    try {
      layout.value = await getCurrentLayoutApi()
      layoutNotPublished.value = false
      if (currentLayer.value > layout.value.layers) {
        currentLayer.value = 1
      }
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) {
        layout.value = null
        layoutNotPublished.value = true
      } else {
        throw err
      }
    }

    const [locList, containerList] = await Promise.all([
      listLocationsApi(),
      listContainersApi(),
      deviceStore.loadDevices(),
      deviceStore.loadReservations(),
      deviceStore.loadLowBatteryThreshold(),
    ])
    locations.value = locList
    containers.value = containerList
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载监控数据失败')
  } finally {
    loading.value = false
  }
}

async function handleClearFault(deviceId: string): Promise<void> {
  try {
    const msg = await deviceStore.clearFault(deviceId)
    ElMessage.success(msg || `已发送清故障指令：${deviceId}`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '清故障失败')
  }
}

function handleSelectCell(coord: SelectedCellCoord | null): void {
  selectedCell.value = coord
  if (coord) selectedDeviceId.value = null
}

function handleSelectDevice(deviceId: string | null): void {
  selectedDeviceId.value = deviceId
  if (deviceId) selectedCell.value = null
}

onMounted(async () => {
  await refreshSnapshot()
  await deviceStore.startRealtime()
  extraUnsubs = [
    realtime.on('TaskProgress', () => {
      void deviceStore.loadReservations()
    }),
    realtime.on('TaskCompleted', () => {
      void refreshSnapshot()
    }),
    realtime.on('LayoutPublished', () => {
      ElMessage.info('检测到新布局版本已发布，正在热刷新监控大屏')
      void refreshSnapshot()
    }),
  ]
  refreshTimer = setInterval(() => {
    if (showReservations.value) {
      void deviceStore.loadReservations()
    }
  }, 5000)
})

onBeforeUnmount(() => {
  if (refreshTimer) {
    clearInterval(refreshTimer)
    refreshTimer = null
  }
  for (const off of extraUnsubs) off()
  extraUnsubs = []
  deviceStore.stopRealtime()
})
</script>

<template>
  <div class="monitor-page">
    <div class="monitor-toolbar">
      <div class="toolbar-left">
        <span class="warehouse-title">{{ layout?.warehouseName || '实时监控大屏' }}</span>
        <el-tag v-if="layout" size="small" type="primary" effect="plain">
          v{{ layout.currentVersionNumber }}
        </el-tag>
        <el-tag size="small" :type="realtimeTag.type" effect="dark">{{ realtimeTag.label }}</el-tag>
        <el-tag v-if="deviceStore.faultCount > 0" size="small" type="danger">
          故障设备 {{ deviceStore.faultCount }}
        </el-tag>
        <el-tag v-if="deviceStore.lowBatteryDevices.length > 0" size="small" type="warning">
          低电量 {{ deviceStore.lowBatteryDevices.length }}
        </el-tag>
      </div>

      <div class="toolbar-right">
        <el-switch v-model="showReservations" active-text="显示预约路径" />
        <el-button size="small" :icon="Refresh" :loading="loading" @click="refreshSnapshot">
          刷新
        </el-button>
      </div>
    </div>

    <div v-if="layoutNotPublished" class="empty-layout-guide">
      <el-empty description="尚未发布仓库布局，请先在建模器绘制网格并发布版本">
        <el-button type="primary" @click="router.push('/warehouse/modeler')">前往仓库建模器</el-button>
      </el-empty>
    </div>

    <div v-else-if="layout" class="monitor-body">
      <div class="canvas-pane">
        <div class="layer-tabs">
          <button
            v-for="l in layout.layers"
            :key="l"
            type="button"
            class="layer-tab"
            :class="{ active: currentLayer === l }"
            @click="currentLayer = l"
          >
            <span>第 {{ l }} 层</span>
            <span class="layer-meta">车 {{ shuttlesOnLayer(l) }}</span>
            <span v-if="liftsAtLayer(l).length > 0" class="lift-chip">
              轿 {{ liftsAtLayer(l).length }}
            </span>
          </button>
        </div>

        <div class="canvas-holder">
          <WarehouseCanvas
            mode="monitor"
            :rows="layout.rows"
            :columns="layout.columns"
            :layer="currentLayer"
            :cells="currentLayerCells"
            :devices="layout.devices"
            :selected-cell="selectedCell"
            :selected-device-id="selectedDeviceId"
            :location-overlays="locationOverlays"
            :live-devices="liveDevices"
            :reservations="currentLayerReservations"
            :show-reservations="showReservations"
            read-only
            @select-cell="handleSelectCell"
            @select-device="handleSelectDevice"
          />
        </div>
      </div>

      <aside class="monitor-sidebar">
        <el-card shadow="never" class="side-card">
          <template #header>
            <div class="card-header">
              <span>选中详情</span>
              <el-button link type="primary" size="small" @click="router.push('/operations/tasks')">
                任务中心
              </el-button>
            </div>
          </template>

          <div v-if="selectedDevice" class="detail-list">
            <div class="detail-row">
              <span class="label">设备编号</span>
              <strong>{{ selectedDevice.deviceId }}</strong>
            </div>
            <div class="detail-row">
              <span class="label">类型 / 状态</span>
              <span>
                {{ DEVICE_KIND_LABELS[selectedDevice.kind] }}
                <el-tag size="small" :type="DEVICE_STATE_META[selectedDevice.state].type">
                  {{ DEVICE_STATE_META[selectedDevice.state].label }}
                </el-tag>
              </span>
            </div>
            <div class="detail-row">
              <span class="label">实时位置</span>
              <span>{{ formatDeviceLocation(selectedDevice) }}</span>
            </div>
            <div v-if="selectedDevice.kind === 'Shuttle'" class="detail-row">
              <span class="label">电量 / 载货</span>
              <span>
                {{ selectedDevice.batteryLevel?.toFixed(1) ?? '--' }}% ·
                {{ selectedDevice.isLoaded ? '载货中' : '空车' }}
                {{ selectedDevice.inHoist ? `· 在轿厢(${selectedDevice.hoistId})` : '' }}
              </span>
            </div>
            <div v-if="isOperatorOrAbove && selectedDevice.state === 'Fault'" class="detail-actions">
              <el-button type="danger" size="small" @click="handleClearFault(selectedDevice.deviceId)">
                发送清故障复位
              </el-button>
            </div>
          </div>

          <div v-else-if="selectedLocation" class="detail-list">
            <div class="detail-row">
              <span class="label">库位编码</span>
              <strong>{{ selectedLocation.code }}</strong>
            </div>
            <div class="detail-row">
              <span class="label">库位状态</span>
              <el-tag size="small" :type="LOCATION_STATUS_META[selectedLocation.status].type">
                {{ LOCATION_STATUS_META[selectedLocation.status].label }}
              </el-tag>
            </div>
            <div v-if="selectedContainer" class="detail-row">
              <span class="label">容器 / 物料</span>
              <span>{{ selectedContainer.barcode }} ({{ selectedContainer.sku }} × {{ selectedContainer.quantity }})</span>
            </div>
          </div>

          <el-empty v-else description="点击画布设备或库位查看实时详情" :image-size="48" />
        </el-card>

        <el-card shadow="never" class="side-card">
          <template #header>
            <div class="card-header">
              <span>实时设备 ({{ deviceStore.devices.length }})</span>
              <el-tag size="small" effect="plain">预约 {{ deviceStore.reservations.length }}</el-tag>
            </div>
          </template>
          <div class="device-mini-list">
            <div
              v-for="dev in deviceStore.devices"
              :key="dev.deviceId"
              class="device-mini-item"
              :class="{ active: selectedDeviceId === dev.deviceId }"
              @click="handleSelectDevice(dev.deviceId)"
            >
              <div class="mini-top">
                <strong>{{ dev.deviceId }}</strong>
                <div class="mini-tags">
                  <el-tag v-if="dev.isLoaded" size="small" type="warning" effect="dark">载货</el-tag>
                  <el-tag v-if="dev.inHoist" size="small" type="primary" effect="plain">轿厢</el-tag>
                  <el-tag size="small" :type="DEVICE_STATE_META[dev.state].type">
                    {{ DEVICE_STATE_META[dev.state].label }}
                  </el-tag>
                </div>
              </div>
              <div class="mini-sub">
                <span>{{ formatDeviceLocation(dev) }}</span>
                <span v-if="dev.batteryLevel !== null">电量 {{ dev.batteryLevel.toFixed(0) }}%</span>
              </div>
            </div>
          </div>
        </el-card>

        <el-card shadow="never" class="side-card alert-card">
          <template #header>
            <div class="card-header">
              <span>实时事件与告警 ({{ deviceStore.alerts.length }})</span>
              <el-button link size="small" @click="deviceStore.clearAlerts()">清空</el-button>
            </div>
          </template>
          <div v-if="deviceStore.alerts.length === 0" class="empty-alerts">暂无告警事件</div>
          <div v-else class="alert-list">
            <div
              v-for="item in deviceStore.alerts"
              :key="item.id"
              class="alert-item"
              :class="`level-${item.level}`"
            >
              <div class="alert-title">{{ item.title }}</div>
              <div class="alert-detail">{{ item.detail }}</div>
              <div class="alert-time">{{ formatDateTime(item.occurredAt) }}</div>
            </div>
          </div>
        </el-card>
      </aside>
    </div>
  </div>
</template>

<style scoped>
.monitor-page {
  display: flex;
  flex-direction: column;
  height: 100%;
  padding: 14px;
  gap: 12px;
}
.monitor-toolbar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 10px 14px;
}
.toolbar-left,
.toolbar-right {
  display: flex;
  align-items: center;
  gap: 10px;
}
.warehouse-title {
  font-weight: 600;
  font-size: 15px;
}
.empty-layout-guide {
  flex: 1;
  display: flex;
  align-items: center;
  justify-content: center;
  background: var(--wcs-surface);
  border-radius: 8px;
}
.monitor-body {
  flex: 1;
  display: grid;
  grid-template-columns: 1fr 340px;
  gap: 12px;
  min-height: 0;
}
.canvas-pane {
  display: flex;
  flex-direction: column;
  gap: 8px;
  min-height: 0;
}
.layer-tabs {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
}
.layer-tab {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  border: 1px solid var(--wcs-border);
  background: var(--wcs-surface);
  border-radius: 6px;
  padding: 6px 12px;
  cursor: pointer;
  font-size: 13px;
}
.layer-tab.active {
  background: #2563eb;
  color: #ffffff;
  border-color: #2563eb;
}
.layer-meta {
  font-size: 11px;
  opacity: 0.85;
}
.lift-chip {
  font-size: 11px;
  padding: 1px 5px;
  border-radius: 4px;
  background: rgba(16, 185, 129, 0.2);
}
.canvas-holder {
  flex: 1;
  min-height: 440px;
}
.monitor-sidebar {
  display: flex;
  flex-direction: column;
  gap: 10px;
  min-height: 0;
  overflow: auto;
}
.side-card :deep(.el-card__header) {
  padding: 10px 14px;
}
.side-card :deep(.el-card__body) {
  padding: 10px 14px;
}
.card-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-weight: 600;
  font-size: 13px;
}
.detail-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
  font-size: 13px;
}
.detail-row {
  display: flex;
  justify-content: space-between;
  gap: 8px;
}
.detail-row .label {
  color: var(--wcs-text-muted);
}
.detail-actions {
  margin-top: 6px;
}
.device-mini-list {
  display: flex;
  flex-direction: column;
  gap: 6px;
  max-height: 210px;
  overflow: auto;
}
.device-mini-item {
  border: 1px solid var(--wcs-border);
  border-radius: 6px;
  padding: 7px 10px;
  cursor: pointer;
  font-size: 12px;
}
.device-mini-item.active {
  border-color: #2563eb;
  background: #eff6ff;
}
.mini-top,
.mini-sub {
  display: flex;
  justify-content: space-between;
  align-items: center;
}
.mini-tags {
  display: flex;
  gap: 4px;
}
.mini-sub {
  margin-top: 4px;
  color: var(--wcs-text-muted);
}
.alert-list {
  display: flex;
  flex-direction: column;
  gap: 6px;
  max-height: 220px;
  overflow: auto;
}
.alert-item {
  border-left: 3px solid #94a3b8;
  background: #f8fafc;
  padding: 6px 8px;
  border-radius: 4px;
  font-size: 12px;
}
.alert-item.level-warning {
  border-left-color: #f59e0b;
  background: #fffbeb;
}
.alert-item.level-error {
  border-left-color: #ef4444;
  background: #fef2f2;
}
.alert-title {
  font-weight: 600;
}
.alert-detail {
  color: #475569;
  margin-top: 2px;
}
.alert-time {
  color: #94a3b8;
  font-size: 11px;
  margin-top: 2px;
}
.empty-alerts {
  text-align: center;
  color: var(--wcs-text-muted);
  font-size: 12px;
  padding: 16px 0;
}
</style>
```

- [ ] **Step 4: 运行测试与类型检查确认通过**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/LiveMonitorView.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }
```
Expected: PASS

- [ ] **Step 5: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LiveMonitorView.spec.ts
git commit -m "feat(web): 实现实时监控大屏（复用 2D 画布、预约路径与实时告警流）"
```

---

### Task 6: 设备管理页（`DevicesView`）+ 充电策略与仿真参数配置弹窗

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/ChargingPolicyDialog.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/SimulationSettingsDialog.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/DevicesView.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/__tests__/SettingsDialogs.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/DevicesView.spec.ts`

**Interfaces:**
- Consumes: `src/stores/devices.ts`、`src/api/settings.ts`、`src/composables/useAuth.ts`、`src/utils/formatters.ts`
- Produces:
  - `ChargingPolicyDialog.vue`: Props `{ modelValue: boolean; initialDeviceId?: string | null; shuttleIds: string[] }`, Emits `update:modelValue`, `saved`
  - `SimulationSettingsDialog.vue`: Props `{ modelValue: boolean }`, Emits `update:modelValue`, `saved`
  - `DevicesView.vue`（挂载于 `/operations/devices`）

- [ ] **Step 1: 编写失败测试（`SettingsDialogs.spec.ts` 与 `DevicesView.spec.ts`）**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/__tests__/SettingsDialogs.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import ChargingPolicyDialog from '@/components/devices/ChargingPolicyDialog.vue'
import SimulationSettingsDialog from '@/components/devices/SimulationSettingsDialog.vue'
import { useAuthStore } from '@/stores/auth'
import * as settingsApi from '@/api/settings'

vi.mock('@/api/settings', () => ({
  listChargingPoliciesApi: vi.fn(),
  updateGlobalChargingPolicyApi: vi.fn(),
  upsertDeviceChargingPolicyApi: vi.fn(),
  getSimulationSettingApi: vi.fn(),
  updateSimulationSettingApi: vi.fn(),
}))

function setAdminSession() {
  const auth = useAuthStore()
  auth.setSession({
    token: 'jwt-admin',
    expiresAt: new Date(Date.now() + 3600_000).toISOString(),
    user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
  })
}

describe('充电策略与仿真参数配置弹窗', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('ChargingPolicyDialog 加载全局策略并支持管理员保存', async () => {
    setAdminSession()
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([
      {
        id: 1,
        deviceId: null,
        lowBatteryThreshold: 20,
        criticalBatteryThreshold: 10,
        targetChargeLevel: 90,
        allowChargeDuringTask: false,
        chargeTaskPriority: 'High',
      },
    ])
    vi.mocked(settingsApi.updateGlobalChargingPolicyApi).mockResolvedValue({
      id: 1,
      deviceId: null,
      lowBatteryThreshold: 20,
      criticalBatteryThreshold: 10,
      targetChargeLevel: 90,
      allowChargeDuringTask: false,
      chargeTaskPriority: 'High',
    })

    const wrapper = mount(ChargingPolicyDialog, {
      props: { modelValue: true, shuttleIds: ['SHUTTLE-01'] },
      global: { plugins: [ElementPlus], stubs: { teleport: true } },
    })
    await flushPromises()

    await wrapper.get('[data-testid="save-charging-btn"]').trigger('click')
    await flushPromises()
    expect(settingsApi.updateGlobalChargingPolicyApi).toHaveBeenCalledTimes(1)
  })

  it('SimulationSettingsDialog 加载 13 项仿真参数并支持管理员保存', async () => {
    setAdminSession()
    const setting = {
      id: 1,
      travelSecondsPerCell: 1,
      forkSecondsPerOperation: 2,
      conveyorSecondsPerSegment: 1.5,
      liftSecondsPerLayer: 4,
      batteryDrainPerCell: 0.2,
      forkBatteryDrain: 0.5,
      chargeRatePerSecond: 0.5,
      targetChargeLevel: 90,
      statusReportIntervalSeconds: 2,
      randomFailureRate: 0.01,
      failOnTaskNumber: 0,
      waitTimeoutSeconds: 60,
      rerouteLimit: 0,
    }
    vi.mocked(settingsApi.getSimulationSettingApi).mockResolvedValue(setting)
    vi.mocked(settingsApi.updateSimulationSettingApi).mockResolvedValue(setting)

    const wrapper = mount(SimulationSettingsDialog, {
      props: { modelValue: true },
      global: { plugins: [ElementPlus], stubs: { teleport: true } },
    })
    await flushPromises()

    await wrapper.get('[data-testid="save-simulation-btn"]').trigger('click')
    await flushPromises()
    expect(settingsApi.updateSimulationSettingApi).toHaveBeenCalledTimes(1)
  })
})
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/DevicesView.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import DevicesView from '@/views/DevicesView.vue'
import { useAuthStore } from '@/stores/auth'
import * as devicesApi from '@/api/devices'
import * as settingsApi from '@/api/settings'

vi.mock('@/api/devices', () => ({
  listDevicesApi: vi.fn(),
  listReservationsApi: vi.fn(),
  clearDeviceFaultApi: vi.fn(),
  queryDeviceStatusApi: vi.fn(),
}))
vi.mock('@/api/settings', () => ({
  listChargingPoliciesApi: vi.fn(),
  getSimulationSettingApi: vi.fn(),
}))
vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: { value: 'connected' },
    connect: vi.fn().mockResolvedValue(undefined),
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: vi.fn(() => vi.fn()),
  }),
}))

describe('DevicesView 设备管理页', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('展示穿梭车电量、坐标、载货与在轿厢徽标，并允许操作员清故障', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-op',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'op1', displayName: '操作员', isActive: true, roles: ['Operator'] },
    })

    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 5101,
        isConnected: true,
        state: 'Fault',
        batteryLevel: 35,
        chargingState: 'NotCharging',
        row: 1,
        column: 3,
        layer: 2,
        isLoaded: true,
        inHoist: true,
        hoistId: 'LIFT-01',
        updatedAt: '2026-11-30T10:00:00Z',
      },
      {
        deviceId: 'LIFT-01',
        kind: 'Lift',
        port: 5301,
        isConnected: true,
        state: 'Idle',
        batteryLevel: null,
        chargingState: 'NotCharging',
        row: 1,
        column: 1,
        layer: 2,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: '2026-11-30T10:00:00Z',
      },
    ])
    vi.mocked(devicesApi.clearDeviceFaultApi).mockResolvedValue('已向设备 SHUTTLE-01 发送清故障指令')
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const wrapper = mount(DevicesView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('SHUTTLE-01')
    expect(wrapper.text()).toContain('轿厢(LIFT-01)')
    expect(wrapper.text()).toContain('载货中')
    expect(wrapper.text()).toContain('在轿厢')

    await wrapper.get('[data-testid="clear-fault-SHUTTLE-01"]').trigger('click')
    await flushPromises()
    expect(devicesApi.clearDeviceFaultApi).toHaveBeenCalledWith('SHUTTLE-01')
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/components/devices/__tests__/SettingsDialogs.spec.ts src/views/__tests__/DevicesView.spec.ts
```
Expected: FAIL

- [ ] **Step 3: 实现 `ChargingPolicyDialog.vue`、`SimulationSettingsDialog.vue` 与 `DevicesView.vue`**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/ChargingPolicyDialog.vue`：

```vue
<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import {
  listChargingPoliciesApi,
  updateGlobalChargingPolicyApi,
  upsertDeviceChargingPolicyApi,
} from '@/api/settings'
import { useAuth } from '@/composables/useAuth'
import type { ChargingPolicyDto, ChargingPriority } from '@/types/wcs'

const props = defineProps<{
  modelValue: boolean
  initialDeviceId?: string | null
  shuttleIds: string[]
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', value: boolean): void
  (e: 'saved'): void
}>()

const { isAdmin } = useAuth()
const loading = ref(false)
const saving = ref(false)
const policies = ref<ChargingPolicyDto[]>([])
const targetScope = ref<string>('__GLOBAL__')

const form = reactive({
  criticalBatteryThreshold: 10,
  lowBatteryThreshold: 20,
  targetChargeLevel: 90,
  allowChargeDuringTask: false,
  chargeTaskPriority: 'High' as ChargingPriority,
})

const scopeOptions = computed(() => [
  { label: '全局默认策略（同步仿真目标电量）', value: '__GLOBAL__' },
  ...props.shuttleIds.map((id) => ({ label: `单车覆写：${id}`, value: id })),
])

function applyPolicyForScope(scope: string): void {
  const matched =
    scope === '__GLOBAL__'
      ? policies.value.find((p) => !p.deviceId)
      : policies.value.find((p) => p.deviceId === scope) ?? policies.value.find((p) => !p.deviceId)
  if (!matched) return
  form.criticalBatteryThreshold = matched.criticalBatteryThreshold
  form.lowBatteryThreshold = matched.lowBatteryThreshold
  form.targetChargeLevel = matched.targetChargeLevel
  form.allowChargeDuringTask = matched.allowChargeDuringTask
  form.chargeTaskPriority = matched.chargeTaskPriority
}

async function loadPolicies(): Promise<void> {
  loading.value = true
  try {
    policies.value = await listChargingPoliciesApi()
    targetScope.value = props.initialDeviceId || '__GLOBAL__'
    applyPolicyForScope(targetScope.value)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载充电策略失败')
  } finally {
    loading.value = false
  }
}

watch(
  () => props.modelValue,
  (open) => {
    if (open) void loadPolicies()
  },
  { immediate: true },
)

watch(targetScope, (scope) => {
  applyPolicyForScope(scope)
})

async function handleSave(): Promise<void> {
  if (!isAdmin.value) return
  if (
    !(
      form.criticalBatteryThreshold <= form.lowBatteryThreshold &&
      form.lowBatteryThreshold <= form.targetChargeLevel
    )
  ) {
    ElMessage.warning('阈值必须满足：紧急电量 ≤ 低电量阈值 ≤ 目标电量')
    return
  }

  saving.value = true
  try {
    const payload = {
      lowBatteryThreshold: form.lowBatteryThreshold,
      criticalBatteryThreshold: form.criticalBatteryThreshold,
      targetChargeLevel: form.targetChargeLevel,
      allowChargeDuringTask: form.allowChargeDuringTask,
      chargeTaskPriority: form.chargeTaskPriority,
    }
    if (targetScope.value === '__GLOBAL__') {
      await updateGlobalChargingPolicyApi(payload)
    } else {
      await upsertDeviceChargingPolicyApi(targetScope.value, payload)
    }
    ElMessage.success('充电策略已保存')
    emit('saved')
    emit('update:modelValue', false)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '保存充电策略失败')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <el-dialog
    :model-value="modelValue"
    title="穿梭车充电策略配置"
    width="520px"
    destroy-on-close
    @update:model-value="emit('update:modelValue', $event)"
  >
    <el-alert
      v-if="!isAdmin"
      type="info"
      :closable="false"
      show-icon
      title="当前账号仅具备只读查看权限，如需修改策略请使用 Admin 账号登录。"
      style="margin-bottom: 14px"
    />

    <el-form v-loading="loading" label-width="140px" :disabled="!isAdmin">
      <el-form-item label="作用范围">
        <el-select v-model="targetScope" style="width: 100%" :disabled="false">
          <el-option
            v-for="opt in scopeOptions"
            :key="opt.value"
            :label="opt.label"
            :value="opt.value"
          />
        </el-select>
      </el-form-item>

      <el-form-item label="紧急电量阈值 (%)">
        <el-input-number v-model="form.criticalBatteryThreshold" :min="1" :max="99" :step="1" />
      </el-form-item>

      <el-form-item label="低电量阈值 (%)">
        <el-input-number v-model="form.lowBatteryThreshold" :min="1" :max="99" :step="1" />
      </el-form-item>

      <el-form-item label="目标充电电量 (%)">
        <el-input-number v-model="form.targetChargeLevel" :min="10" :max="100" :step="1" />
      </el-form-item>

      <el-form-item label="充电任务优先级">
        <el-select v-model="form.chargeTaskPriority" style="width: 160px">
          <el-option label="高 (High)" value="High" />
          <el-option label="普通 (Normal)" value="Normal" />
          <el-option label="低 (Low)" value="Low" />
        </el-select>
      </el-form-item>

      <el-form-item label="允许任务中途充电">
        <el-switch v-model="form.allowChargeDuringTask" />
      </el-form-item>
    </el-form>

    <template #footer>
      <el-button @click="emit('update:modelValue', false)">关闭</el-button>
      <el-button
        v-if="isAdmin"
        type="primary"
        data-testid="save-charging-btn"
        :loading="saving"
        @click="handleSave"
      >
        保存策略
      </el-button>
    </template>
  </el-dialog>
</template>
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/SimulationSettingsDialog.vue`：

```vue
<script setup lang="ts">
import { reactive, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { getSimulationSettingApi, updateSimulationSettingApi } from '@/api/settings'
import { useAuth } from '@/composables/useAuth'
import type { UpdateSimulationSettingRequest } from '@/types/wcs'

const props = defineProps<{
  modelValue: boolean
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', value: boolean): void
  (e: 'saved'): void
}>()

const { isAdmin } = useAuth()
const loading = ref(false)
const saving = ref(false)

const form = reactive<UpdateSimulationSettingRequest>({
  travelSecondsPerCell: 1,
  forkSecondsPerOperation: 2,
  conveyorSecondsPerSegment: 1.5,
  liftSecondsPerLayer: 4,
  batteryDrainPerCell: 0.2,
  forkBatteryDrain: 0.5,
  chargeRatePerSecond: 0.5,
  targetChargeLevel: 90,
  statusReportIntervalSeconds: 2,
  randomFailureRate: 0.01,
  failOnTaskNumber: 0,
  waitTimeoutSeconds: 60,
  rerouteLimit: 0,
})

async function loadSetting(): Promise<void> {
  loading.value = true
  try {
    const data = await getSimulationSettingApi()
    Object.assign(form, {
      travelSecondsPerCell: data.travelSecondsPerCell,
      forkSecondsPerOperation: data.forkSecondsPerOperation,
      conveyorSecondsPerSegment: data.conveyorSecondsPerSegment,
      liftSecondsPerLayer: data.liftSecondsPerLayer,
      batteryDrainPerCell: data.batteryDrainPerCell,
      forkBatteryDrain: data.forkBatteryDrain,
      chargeRatePerSecond: data.chargeRatePerSecond,
      targetChargeLevel: data.targetChargeLevel,
      statusReportIntervalSeconds: data.statusReportIntervalSeconds,
      randomFailureRate: data.randomFailureRate,
      failOnTaskNumber: data.failOnTaskNumber,
      waitTimeoutSeconds: data.waitTimeoutSeconds,
      rerouteLimit: data.rerouteLimit,
    })
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载仿真参数失败')
  } finally {
    loading.value = false
  }
}

watch(
  () => props.modelValue,
  (open) => {
    if (open) void loadSetting()
  },
  { immediate: true },
)

async function handleSave(): Promise<void> {
  if (!isAdmin.value) return
  saving.value = true
  try {
    await updateSimulationSettingApi({ ...form })
    ElMessage.success('仿真与调度参数已保存（模拟器将在 5 秒内自动热重载）')
    emit('saved')
    emit('update:modelValue', false)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '保存仿真参数失败')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <el-dialog
    :model-value="modelValue"
    title="仿真与调度参数配置"
    width="680px"
    destroy-on-close
    @update:model-value="emit('update:modelValue', $event)"
  >
    <el-alert
      v-if="!isAdmin"
      type="info"
      :closable="false"
      show-icon
      title="当前账号仅具备只读查看权限，修改仿真与故障注入参数需 Admin 角色。"
      style="margin-bottom: 12px"
    />

    <el-form v-loading="loading" label-width="160px" :disabled="!isAdmin">
      <el-divider content-position="left">设备动作耗时</el-divider>
      <el-row :gutter="12">
        <el-col :span="12">
          <el-form-item label="穿梭车每格耗时 (s)">
            <el-input-number v-model="form.travelSecondsPerCell" :min="0.1" :max="60" :step="0.1" :precision="1" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="叉取/放货耗时 (s)">
            <el-input-number v-model="form.forkSecondsPerOperation" :min="0.1" :max="60" :step="0.1" :precision="1" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="输送线每段耗时 (s)">
            <el-input-number v-model="form.conveyorSecondsPerSegment" :min="0.1" :max="60" :step="0.1" :precision="1" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="提升机每层耗时 (s)">
            <el-input-number v-model="form.liftSecondsPerLayer" :min="0.1" :max="60" :step="0.5" :precision="1" />
          </el-form-item>
        </el-col>
      </el-row>

      <el-divider content-position="left">耗电与充电模型</el-divider>
      <el-row :gutter="12">
        <el-col :span="12">
          <el-form-item label="每格耗电 (%)">
            <el-input-number v-model="form.batteryDrainPerCell" :min="0" :max="50" :step="0.1" :precision="2" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="叉取耗电 (%)">
            <el-input-number v-model="form.forkBatteryDrain" :min="0" :max="50" :step="0.1" :precision="2" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="充电速率 (%/s)">
            <el-input-number v-model="form.chargeRatePerSecond" :min="0.1" :max="50" :step="0.1" :precision="2" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="目标充电电量 (%)">
            <el-input-number v-model="form.targetChargeLevel" :min="10" :max="100" :step="1" />
          </el-form-item>
        </el-col>
      </el-row>

      <el-divider content-position="left">故障注入与上报周期</el-divider>
      <el-row :gutter="12">
        <el-col :span="12">
          <el-form-item label="随机故障率 (0-1)">
            <el-input-number v-model="form.randomFailureRate" :min="0" :max="1" :step="0.01" :precision="3" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="指定第 N 次任务故障">
            <el-input-number v-model="form.failOnTaskNumber" :min="0" :max="1000" :step="1" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="状态上报周期 (s)">
            <el-input-number v-model="form.statusReportIntervalSeconds" :min="1" :max="60" :step="1" />
          </el-form-item>
        </el-col>
      </el-row>

      <el-divider content-position="left">冲突等待与改道策略</el-divider>
      <el-row :gutter="12">
        <el-col :span="12">
          <el-form-item label="等待超时改道 (s)">
            <el-input-number v-model="form.waitTimeoutSeconds" :min="5" :max="600" :step="5" />
          </el-form-item>
        </el-col>
        <el-col :span="12">
          <el-form-item label="改道失败上限 (0=不限)">
            <el-input-number v-model="form.rerouteLimit" :min="0" :max="100" :step="1" />
          </el-form-item>
        </el-col>
      </el-row>
    </el-form>

    <template #footer>
      <el-button @click="emit('update:modelValue', false)">关闭</el-button>
      <el-button
        v-if="isAdmin"
        type="primary"
        data-testid="save-simulation-btn"
        :loading="saving"
        @click="handleSave"
      >
        保存参数
      </el-button>
    </template>
  </el-dialog>
</template>
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/DevicesView.vue`：

```vue
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { Refresh, Setting, Lightning } from '@element-plus/icons-vue'
import { useDeviceStore } from '@/stores/devices'
import { useAuth } from '@/composables/useAuth'
import ChargingPolicyDialog from '@/components/devices/ChargingPolicyDialog.vue'
import SimulationSettingsDialog from '@/components/devices/SimulationSettingsDialog.vue'
import type { DeviceKind } from '@/types/layout'
import {
  CHARGING_STATE_META,
  DEVICE_KIND_LABELS,
  DEVICE_STATE_META,
  formatDateTime,
  formatDeviceLocation,
} from '@/utils/formatters'

const deviceStore = useDeviceStore()
const { isAdmin, isOperatorOrAbove } = useAuth()

const kindFilter = ref<'All' | DeviceKind>('All')
const chargingDialogOpen = ref(false)
const chargingTargetDevice = ref<string | null>(null)
const simulationDialogOpen = ref(false)
const busyDeviceId = ref<string | null>(null)

const filteredDevices = computed(() => {
  if (kindFilter.value === 'All') return deviceStore.devices
  return deviceStore.devices.filter((d) => d.kind === kindFilter.value)
})

const shuttleIds = computed(() => deviceStore.shuttles.map((s) => s.deviceId))

function batteryColor(level: number | null): string {
  if (level === null) return '#94a3b8'
  if (level <= deviceStore.lowBatteryThreshold) return '#ef4444'
  if (level <= 45) return '#f59e0b'
  return '#22c55e'
}

function openChargingDialog(deviceId: string | null = null): void {
  chargingTargetDevice.value = deviceId
  chargingDialogOpen.value = true
}

async function handleClearFault(deviceId: string): Promise<void> {
  busyDeviceId.value = deviceId
  try {
    const msg = await deviceStore.clearFault(deviceId)
    ElMessage.success(msg || `已向 ${deviceId} 发送清故障指令`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '清故障失败')
  } finally {
    busyDeviceId.value = null
  }
}

async function handleQueryStatus(deviceId: string): Promise<void> {
  busyDeviceId.value = deviceId
  try {
    const msg = await deviceStore.queryStatus(deviceId)
    ElMessage.success(msg || `已向 ${deviceId} 发送状态查询`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '状态查询失败')
  } finally {
    busyDeviceId.value = null
  }
}

async function refreshAll(): Promise<void> {
  try {
    await Promise.all([deviceStore.loadDevices(), deviceStore.loadLowBatteryThreshold()])
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '刷新设备状态失败')
  }
}

onMounted(async () => {
  await refreshAll()
  await deviceStore.startRealtime()
})

onBeforeUnmount(() => {
  deviceStore.stopRealtime()
})
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="toolbar-left">
        <el-radio-group v-model="kindFilter" size="small">
          <el-radio-button value="All">全部 ({{ deviceStore.devices.length }})</el-radio-button>
          <el-radio-button value="Shuttle">穿梭车 ({{ deviceStore.shuttles.length }})</el-radio-button>
          <el-radio-button value="Lift">提升机 ({{ deviceStore.lifts.length }})</el-radio-button>
          <el-radio-button value="Conveyor">输送线 ({{ deviceStore.conveyors.length }})</el-radio-button>
        </el-radio-group>

        <el-tag type="success" effect="plain">在线 {{ deviceStore.onlineCount }}/{{ deviceStore.devices.length }}</el-tag>
        <el-tag v-if="deviceStore.faultCount > 0" type="danger">故障 {{ deviceStore.faultCount }}</el-tag>
      </div>

      <div class="toolbar-right">
        <el-button size="small" :icon="Lightning" @click="openChargingDialog(null)">
          充电策略
        </el-button>
        <el-button size="small" :icon="Setting" @click="simulationDialogOpen = true">
          仿真与调度参数
        </el-button>
        <el-button size="small" :icon="Refresh" :loading="deviceStore.loading" @click="refreshAll">
          刷新
        </el-button>
      </div>
    </div>

    <el-empty v-if="filteredDevices.length === 0" description="暂无设备，请先在仓库建模器发布布局" />

    <div v-else class="device-grid">
      <el-card
        v-for="dev in filteredDevices"
        :key="dev.deviceId"
        shadow="hover"
        class="device-card"
        :class="{ 'is-fault': dev.state === 'Fault' }"
      >
        <template #header>
          <div class="card-head">
            <div class="card-title">
              <span class="conn-dot" :class="{ online: dev.isConnected }" />
              <strong>{{ dev.deviceId }}</strong>
              <span class="kind-sub">{{ DEVICE_KIND_LABELS[dev.kind] }}</span>
            </div>
            <el-tag size="small" :type="DEVICE_STATE_META[dev.state].type">
              {{ DEVICE_STATE_META[dev.state].label }}
            </el-tag>
          </div>
        </template>

        <div class="card-body">
          <div class="info-row">
            <span class="label">TCP 端口</span>
            <span>{{ dev.port || '--' }}（{{ dev.isConnected ? '已连接' : '未连接' }}）</span>
          </div>
          <div class="info-row">
            <span class="label">实时坐标</span>
            <strong>{{ formatDeviceLocation(dev) }}</strong>
          </div>

          <template v-if="dev.kind === 'Shuttle'">
            <div class="battery-block">
              <div class="info-row">
                <span class="label">电量 / 充电</span>
                <el-tag size="small" :type="CHARGING_STATE_META[dev.chargingState].type" effect="plain">
                  {{ CHARGING_STATE_META[dev.chargingState].label }}
                </el-tag>
              </div>
              <el-progress
                :percentage="Math.round(dev.batteryLevel ?? 0)"
                :color="batteryColor(dev.batteryLevel)"
                :stroke-width="10"
              />
            </div>

            <div class="badge-row">
              <el-tag :type="dev.isLoaded ? 'warning' : 'info'" size="small" :effect="dev.isLoaded ? 'dark' : 'plain'">
                {{ dev.isLoaded ? '载货中' : '空车' }}
              </el-tag>
              <el-tag v-if="dev.inHoist" type="primary" size="small" effect="dark">
                在轿厢 ({{ dev.hoistId || '提升机' }})
              </el-tag>
              <el-tag v-else type="info" size="small" effect="plain">网格行驶态</el-tag>
            </div>
          </template>

          <div class="info-row muted">
            <span class="label">最近上报</span>
            <span>{{ formatDateTime(dev.updatedAt) }}</span>
          </div>

          <div class="card-actions">
            <el-button
              v-if="isOperatorOrAbove"
              size="small"
              :type="dev.state === 'Fault' ? 'danger' : 'default'"
              :plain="dev.state !== 'Fault'"
              :loading="busyDeviceId === dev.deviceId"
              :data-testid="`clear-fault-${dev.deviceId}`"
              @click="handleClearFault(dev.deviceId)"
            >
              清故障
            </el-button>
            <el-button
              v-if="isOperatorOrAbove"
              size="small"
              plain
              :loading="busyDeviceId === dev.deviceId"
              @click="handleQueryStatus(dev.deviceId)"
            >
              查状态
            </el-button>
            <el-button
              v-if="isAdmin && dev.kind === 'Shuttle'"
              size="small"
              link
              type="primary"
              @click="openChargingDialog(dev.deviceId)"
            >
              单车策略
            </el-button>
          </div>
        </div>
      </el-card>
    </div>

    <ChargingPolicyDialog
      v-model="chargingDialogOpen"
      :initial-device-id="chargingTargetDevice"
      :shuttle-ids="shuttleIds"
      @saved="deviceStore.loadLowBatteryThreshold()"
    />
    <SimulationSettingsDialog v-model="simulationDialogOpen" />
  </div>
</template>

<style scoped>
.page-container {
  padding: 16px;
  display: flex;
  flex-direction: column;
  gap: 14px;
}
.toolbar-card {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  align-items: center;
  gap: 10px;
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 12px 14px;
}
.toolbar-left,
.toolbar-right {
  display: flex;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
}
.device-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(310px, 1fr));
  gap: 14px;
}
.device-card.is-fault {
  border-color: #f87171;
}
.card-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
}
.card-title {
  display: flex;
  align-items: center;
  gap: 8px;
}
.conn-dot {
  width: 9px;
  height: 9px;
  border-radius: 50%;
  background: #94a3b8;
}
.conn-dot.online {
  background: #22c55e;
}
.kind-sub {
  font-size: 12px;
  color: var(--wcs-text-muted);
}
.card-body {
  display: flex;
  flex-direction: column;
  gap: 10px;
  font-size: 13px;
}
.info-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
}
.info-row .label {
  color: var(--wcs-text-muted);
}
.info-row.muted {
  font-size: 12px;
  color: var(--wcs-text-muted);
}
.battery-block {
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.badge-row {
  display: flex;
  gap: 6px;
  flex-wrap: wrap;
}
.card-actions {
  display: flex;
  gap: 8px;
  padding-top: 6px;
  border-top: 1px solid var(--wcs-border);
}
</style>
```

- [ ] **Step 4: 运行测试与类型检查确认通过**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/components/devices/__tests__/SettingsDialogs.spec.ts src/views/__tests__/DevicesView.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }
```
Expected: PASS

- [ ] **Step 5: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/components/devices/ChargingPolicyDialog.vue WcsDemoSolution/src/WcsDemo.Web/src/components/devices/SimulationSettingsDialog.vue WcsDemoSolution/src/WcsDemo.Web/src/views/DevicesView.vue WcsDemoSolution/src/WcsDemo.Web/src/components/devices/__tests__/SettingsDialogs.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/DevicesView.spec.ts
git commit -m "feat(web): 实现设备管理页、充电策略与仿真调度参数配置弹窗"
```

---

### Task 7: 任务中心（`TasksView`）+ 任务详情与清障/恢复时间线抽屉（`TaskDetailDrawer`）

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/tasks/TaskDetailDrawer.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/TasksView.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/TasksView.spec.ts`

**Interfaces:**
- Consumes: `src/api/tasks.ts`、`src/composables/useRealtime.ts`、`src/composables/useAuth.ts`、`src/utils/formatters.ts`
- Produces:
  - `TaskDetailDrawer.vue`: Props `{ modelValue: boolean; task: TransferTaskDto | null; allTasks: TransferTaskDto[] }`, Emits `update:modelValue`, `select-task(task: TransferTaskDto)`
  - `TasksView.vue`（挂载于 `/operations/tasks`，支持 `?orderNo=...` 与 `?taskNo=...` 路由参数预过滤）

- [ ] **Step 1: 编写 `TasksView.spec.ts` 失败测试**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/TasksView.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus, { ElMessageBox } from 'element-plus'
import TasksView from '@/views/TasksView.vue'
import { useAuthStore } from '@/stores/auth'
import * as tasksApi from '@/api/tasks'

vi.mock('@/api/tasks', () => ({
  listTasksApi: vi.fn(),
  listTaskStepsApi: vi.fn(),
  listTaskEventsApi: vi.fn(),
  requeueTaskApi: vi.fn(),
}))
vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: { value: 'connected' },
    connect: vi.fn().mockResolvedValue(undefined),
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: vi.fn(() => vi.fn()),
  }),
}))

describe('TasksView 任务中心与清障恢复时间线', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('展示父任务与清障/恢复时间线，并支持失败任务重新下发', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-op',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'op1', displayName: '操作员', isActive: true, roles: ['Operator'] },
    })

    const parentTask = {
      id: 100,
      taskNo: 'TSK-100',
      type: 'Outbound' as const,
      priority: 10,
      status: 'Failed' as const,
      sourceCode: 'R1-C04-L1',
      targetCode: 'CONVEYOR-01',
      orderNo: 'OUT-001',
      parentTaskId: null,
      rerouteCount: 1,
      waitingForClearance: false,
      errorCode: 'DEVICE_FAULT',
      createdAt: '2026-11-30T10:00:00Z',
      startedAt: '2026-11-30T10:01:00Z',
      finishedAt: '2026-11-30T10:02:00Z',
    }
    const clearanceTask = {
      id: 101,
      taskNo: 'TSK-101',
      type: 'Clearance' as const,
      priority: 20,
      status: 'Completed' as const,
      sourceCode: 'R1-C03-L1',
      targetCode: 'BUF-L1-01',
      orderNo: 'MOV-101',
      parentTaskId: 100,
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: null,
      createdAt: '2026-11-30T10:00:05Z',
      startedAt: '2026-11-30T10:00:10Z',
      finishedAt: '2026-11-30T10:00:40Z',
    }

    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([parentTask, clearanceTask])
    vi.mocked(tasksApi.listTaskStepsApi).mockResolvedValue([
      {
        id: 1,
        transferTaskId: 100,
        deviceId: 'SHUTTLE-01',
        command: 'MoveTo',
        argsJson: '{"row":1,"column":4}',
        segmentIndex: 1,
        resourceKey: 'Cell(1,1,4)',
        fromRow: 1,
        fromColumn: 3,
        fromLayer: 1,
        toRow: 1,
        toColumn: 4,
        toLayer: 1,
        status: 'Failed',
        errorCode: 'DEVICE_FAULT',
        createdAt: '2026-11-30T10:01:00Z',
        startedAt: '2026-11-30T10:01:00Z',
        finishedAt: '2026-11-30T10:02:00Z',
      },
    ])
    vi.mocked(tasksApi.listTaskEventsApi).mockImplementation(async (taskId) => {
      if (taskId === 100) {
        return [
          {
            id: 10,
            transferTaskId: 100,
            type: 'Clearance',
            detail: '生成清障子任务 TSK-101',
            occurredAt: '2026-11-30T10:00:05Z',
          },
        ]
      }
      return [
        {
          id: 11,
          transferTaskId: 101,
          type: 'Clearance',
          detail: '阻挡货已移入缓冲位 BUF-L1-01',
          occurredAt: '2026-11-30T10:00:40Z',
        },
      ]
    })
    vi.mocked(tasksApi.requeueTaskApi).mockResolvedValue({ ...parentTask, status: 'Queued', errorCode: null })
    vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/operations/tasks', name: 'Tasks', component: TasksView }],
    })
    await router.push('/operations/tasks')
    await router.isReady()

    const wrapper = mount(TasksView, {
      global: { plugins: [ElementPlus, router], stubs: { teleport: true } },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('TSK-100')
    expect(wrapper.text()).toContain('DEVICE_FAULT')

    // 打开详情与清障时间线抽屉
    await wrapper.get('[data-testid="detail-task-100"]').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('生成清障子任务 TSK-101')
    expect(wrapper.text()).toContain('阻挡货已移入缓冲位 BUF-L1-01')

    // 触发失败重发
    await wrapper.get('[data-testid="requeue-task-100"]').trigger('click')
    await flushPromises()
    expect(tasksApi.requeueTaskApi).toHaveBeenCalledWith(100)
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/TasksView.spec.ts
```
Expected: FAIL

- [ ] **Step 3: 实现 `TaskDetailDrawer.vue` 与 `TasksView.vue`**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/components/tasks/TaskDetailDrawer.vue`：

```vue
<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { listTaskEventsApi, listTaskStepsApi } from '@/api/tasks'
import type { TaskEventDto, TaskStepDto, TransferTaskDto } from '@/types/wcs'
import {
  TASK_EVENT_TYPE_META,
  TASK_STATUS_META,
  TASK_STEP_STATUS_META,
  TASK_TYPE_META,
  formatCoord,
  formatDateTime,
} from '@/utils/formatters'

interface TimelineEntry {
  key: string
  taskNo: string
  badge: string
  tagType: 'primary' | 'success' | 'warning' | 'danger' | 'info'
  detail: string
  occurredAt: string
}

const props = defineProps<{
  modelValue: boolean
  task: TransferTaskDto | null
  allTasks: TransferTaskDto[]
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', value: boolean): void
  (e: 'select-task', task: TransferTaskDto): void
}>()

const loading = ref(false)
const steps = ref<TaskStepDto[]>([])
const timeline = ref<TimelineEntry[]>([])

const parentTask = computed(() => {
  if (!props.task?.parentTaskId) return null
  return props.allTasks.find((t) => t.id === props.task!.parentTaskId) ?? null
})

const childTasks = computed(() => {
  if (!props.task) return []
  return props.allTasks.filter((t) => t.parentTaskId === props.task!.id)
})

async function loadDetails(): Promise<void> {
  if (!props.task) return
  loading.value = true
  try {
    const current = props.task
    const relatedTasks = [current, ...childTasks.value]
    const [stepList, ...eventLists] = await Promise.all([
      listTaskStepsApi(current.id),
      ...relatedTasks.map((t) => listTaskEventsApi(t.id)),
    ])
    steps.value = stepList

    const merged: TimelineEntry[] = []
    relatedTasks.forEach((t, idx) => {
      const events: TaskEventDto[] = eventLists[idx] ?? []
      if (t.id !== current.id) {
        merged.push({
          key: `child-create-${t.id}`,
          taskNo: t.taskNo,
          badge: TASK_TYPE_META[t.type].label,
          tagType: t.type === 'Restore' ? 'success' : 'warning',
          detail: `子任务创建：${t.sourceCode} → ${t.targetCode}（状态：${TASK_STATUS_META[t.status].label}）`,
          occurredAt: t.createdAt,
        })
      }
      for (const ev of events) {
        const meta = TASK_EVENT_TYPE_META[ev.type]
        merged.push({
          key: `ev-${t.id}-${ev.id}`,
          taskNo: t.taskNo,
          badge: meta.label,
          tagType: meta.type,
          detail: ev.detail,
          occurredAt: ev.occurredAt,
        })
      }
      if (t.id !== current.id && t.finishedAt) {
        merged.push({
          key: `child-finish-${t.id}`,
          taskNo: t.taskNo,
          badge: `${TASK_TYPE_META[t.type].label}结束`,
          tagType: t.status === 'Completed' ? 'success' : 'danger',
          detail: `子任务${TASK_STATUS_META[t.status].label}${t.errorCode ? `（${t.errorCode}）` : ''}`,
          occurredAt: t.finishedAt,
        })
      }
    })

    merged.sort((a, b) => Date.parse(a.occurredAt) - Date.parse(b.occurredAt))
    timeline.value = merged
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载任务步骤与时间线失败')
  } finally {
    loading.value = false
  }
}

watch(
  () => [props.modelValue, props.task?.id],
  ([open]) => {
    if (open && props.task) {
      void loadDetails()
    }
  },
  { immediate: true },
)
</script>

<template>
  <el-drawer
    :model-value="modelValue"
    :title="task ? `任务详情：${task.taskNo}` : '任务详情'"
    size="680px"
    destroy-on-close
    @update:model-value="emit('update:modelValue', $event)"
  >
    <div v-if="task" v-loading="loading" class="drawer-body">
      <el-descriptions :column="2" border size="small">
        <el-descriptions-item label="任务号">{{ task.taskNo }}</el-descriptions-item>
        <el-descriptions-item label="任务类型">
          <el-tag size="small" :type="TASK_TYPE_META[task.type].type">
            {{ TASK_TYPE_META[task.type].label }}
          </el-tag>
        </el-descriptions-item>
        <el-descriptions-item label="当前状态">
          <el-tag size="small" :type="TASK_STATUS_META[task.status].type">
            {{ TASK_STATUS_META[task.status].label }}
          </el-tag>
          <el-tag v-if="task.waitingForClearance" size="small" type="warning" style="margin-left: 6px">
            等待清障
          </el-tag>
        </el-descriptions-item>
        <el-descriptions-item label="改道次数">{{ task.rerouteCount }}</el-descriptions-item>
        <el-descriptions-item label="起点 → 终点" :span="2">
          {{ task.sourceCode }} → {{ task.targetCode }}
        </el-descriptions-item>
        <el-descriptions-item label="关联单号">{{ task.orderNo || '--' }}</el-descriptions-item>
        <el-descriptions-item label="故障码">
          <span :class="{ 'err-text': Boolean(task.errorCode) }">{{ task.errorCode || '无' }}</span>
        </el-descriptions-item>
        <el-descriptions-item label="创建时间">{{ formatDateTime(task.createdAt) }}</el-descriptions-item>
        <el-descriptions-item label="完成时间">{{ formatDateTime(task.finishedAt) }}</el-descriptions-item>
      </el-descriptions>

      <div v-if="parentTask || childTasks.length > 0" class="relation-box">
        <div class="section-title">父子任务关联（清障 / 恢复链）</div>
        <div class="relation-chips">
          <el-button v-if="parentTask" size="small" plain @click="emit('select-task', parentTask)">
            父任务：{{ parentTask.taskNo }}（{{ TASK_TYPE_META[parentTask.type].label }}）
          </el-button>
          <el-button
            v-for="child in childTasks"
            :key="child.id"
            size="small"
            type="warning"
            plain
            @click="emit('select-task', child)"
          >
            {{ TASK_TYPE_META[child.type].label }}：{{ child.taskNo }}（{{ TASK_STATUS_META[child.status].label }}）
          </el-button>
        </div>
      </div>

      <div class="section-block">
        <div class="section-title">清障、恢复与调度事件时间线 ({{ timeline.length }})</div>
        <el-empty v-if="timeline.length === 0" description="暂无调度事件记录" :image-size="48" />
        <el-timeline v-else>
          <el-timeline-item
            v-for="entry in timeline"
            :key="entry.key"
            :timestamp="formatDateTime(entry.occurredAt)"
            placement="top"
          >
            <div class="timeline-row">
              <el-tag size="small" :type="entry.tagType">{{ entry.badge }}</el-tag>
              <span class="timeline-task">{{ entry.taskNo }}</span>
            </div>
            <div class="timeline-detail">{{ entry.detail }}</div>
          </el-timeline-item>
        </el-timeline>
      </div>

      <div class="section-block">
        <div class="section-title">设备子任务步骤 ({{ steps.length }})</div>
        <el-table :data="steps" size="small" border>
          <el-table-column prop="segmentIndex" label="段" width="52" />
          <el-table-column prop="deviceId" label="设备" width="110" />
          <el-table-column prop="command" label="指令" width="95" />
          <el-table-column label="起止格" min-width="150">
            <template #default="{ row }">
              {{ formatCoord(row.fromRow, row.fromColumn, row.fromLayer) }} →
              {{ formatCoord(row.toRow, row.toColumn, row.toLayer) }}
            </template>
          </el-table-column>
          <el-table-column prop="resourceKey" label="资源键" min-width="115" show-overflow-tooltip />
          <el-table-column label="状态" width="84">
            <template #default="{ row }">
              <el-tag size="small" :type="TASK_STEP_STATUS_META[row.status as keyof typeof TASK_STEP_STATUS_META].type">
                {{ TASK_STEP_STATUS_META[row.status as keyof typeof TASK_STEP_STATUS_META].label }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="errorCode" label="故障码" width="100" />
        </el-table>
      </div>
    </div>
  </el-drawer>
</template>

<style scoped>
.drawer-body {
  display: flex;
  flex-direction: column;
  gap: 16px;
}
.section-block,
.relation-box {
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.section-title {
  font-weight: 600;
  font-size: 14px;
}
.relation-chips {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
}
.timeline-row {
  display: flex;
  align-items: center;
  gap: 8px;
}
.timeline-task {
  font-size: 12px;
  color: var(--wcs-text-muted);
}
.timeline-detail {
  margin-top: 4px;
  font-size: 13px;
}
.err-text {
  color: #dc2626;
  font-weight: 600;
}
</style>
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/TasksView.vue`：

```vue
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Refresh } from '@element-plus/icons-vue'
import { listTasksApi, requeueTaskApi } from '@/api/tasks'
import { useRealtime } from '@/composables/useRealtime'
import { useAuth } from '@/composables/useAuth'
import TaskDetailDrawer from '@/components/tasks/TaskDetailDrawer.vue'
import type { TransferTaskStatus, TransferTaskType } from '@/types/realtime'
import type { TransferTaskDto } from '@/types/wcs'
import { TASK_STATUS_META, TASK_TYPE_META, formatDateTime } from '@/utils/formatters'

const route = useRoute()
const realtime = useRealtime()
const { isOperatorOrAbove } = useAuth()

const loading = ref(false)
const tasks = ref<TransferTaskDto[]>([])
const statusFilter = ref<TransferTaskStatus | ''>('')
const typeFilter = ref<TransferTaskType | ''>('')
const keyword = ref(String(route.query.orderNo || route.query.taskNo || ''))
const take = ref(200)
const drawerOpen = ref(false)
const selectedTask = ref<TransferTaskDto | null>(null)
const requeueingId = ref<number | null>(null)

let unsubs: Array<() => void> = []

const filteredTasks = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  if (!kw) return tasks.value
  return tasks.value.filter(
    (t) =>
      t.taskNo.toLowerCase().includes(kw) ||
      (t.orderNo ?? '').toLowerCase().includes(kw) ||
      t.sourceCode.toLowerCase().includes(kw) ||
      t.targetCode.toLowerCase().includes(kw),
  )
})

async function loadTasks(): Promise<void> {
  loading.value = true
  try {
    tasks.value = await listTasksApi({
      status: statusFilter.value || null,
      type: typeFilter.value || null,
      take: take.value,
    })
    if (selectedTask.value) {
      const updated = tasks.value.find((t) => t.id === selectedTask.value!.id)
      if (updated) selectedTask.value = updated
    }
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载任务列表失败')
  } finally {
    loading.value = false
  }
}

function openDetail(task: TransferTaskDto): void {
  selectedTask.value = task
  drawerOpen.value = true
}

function canRequeue(task: TransferTaskDto): boolean {
  return (
    isOperatorOrAbove.value &&
    task.status === 'Failed' &&
    (task.errorCode ?? '').toUpperCase() !== 'ORDER_CANCELLED'
  )
}

async function handleRequeue(task: TransferTaskDto): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `确认已清理设备故障并重新下发任务 ${task.taskNo}？`,
      '重新下发确认',
      { type: 'warning', confirmButtonText: '确认重发', cancelButtonText: '取消' },
    )
  } catch {
    return
  }

  requeueingId.value = task.id
  try {
    await requeueTaskApi(task.id)
    ElMessage.success(`任务 ${task.taskNo} 已重新排队等待调度`)
    await loadTasks()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '重新下发失败')
  } finally {
    requeueingId.value = null
  }
}

onMounted(async () => {
  await loadTasks()
  unsubs = [
    realtime.on('TaskProgress', () => void loadTasks()),
    realtime.on('TaskCompleted', () => void loadTasks()),
    realtime.on('TaskFailed', () => void loadTasks()),
    realtime.on('RelocationCreated', () => void loadTasks()),
  ]
  void realtime.connect().catch(() => {})
})

onBeforeUnmount(() => {
  for (const off of unsubs) off()
  unsubs = []
})
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="filters">
        <el-select v-model="statusFilter" clearable placeholder="全部状态" style="width: 130px" @change="loadTasks">
          <el-option v-for="(meta, key) in TASK_STATUS_META" :key="key" :label="meta.label" :value="key" />
        </el-select>
        <el-select v-model="typeFilter" clearable placeholder="全部类型" style="width: 140px" @change="loadTasks">
          <el-option v-for="(meta, key) in TASK_TYPE_META" :key="key" :label="meta.label" :value="key" />
        </el-select>
        <el-input v-model="keyword" clearable placeholder="搜索任务号 / 单号 / 库位" style="width: 220px" />
        <el-select v-model="take" style="width: 110px" @change="loadTasks">
          <el-option label="最近 100" :value="100" />
          <el-option label="最近 200" :value="200" />
          <el-option label="最近 500" :value="500" />
        </el-select>
      </div>
      <el-button :icon="Refresh" :loading="loading" @click="loadTasks">刷新</el-button>
    </div>

    <el-table v-loading="loading" :data="filteredTasks" border stripe>
      <el-table-column prop="taskNo" label="任务号" width="150" />
      <el-table-column label="类型" width="105">
        <template #default="{ row }">
          <el-tag size="small" :type="TASK_TYPE_META[row.type as TransferTaskType].type">
            {{ TASK_TYPE_META[row.type as TransferTaskType].label }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="状态" width="145">
        <template #default="{ row }">
          <el-tag size="small" :type="TASK_STATUS_META[row.status as TransferTaskStatus].type">
            {{ TASK_STATUS_META[row.status as TransferTaskStatus].label }}
          </el-tag>
          <el-tag v-if="row.waitingForClearance" size="small" type="warning" style="margin-left: 4px">
            等清障
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="路径" min-width="190">
        <template #default="{ row }">{{ row.sourceCode }} → {{ row.targetCode }}</template>
      </el-table-column>
      <el-table-column prop="orderNo" label="关联单号" width="145">
        <template #default="{ row }">{{ row.orderNo || '--' }}</template>
      </el-table-column>
      <el-table-column label="父任务" width="85">
        <template #default="{ row }">{{ row.parentTaskId ? `#${row.parentTaskId}` : '--' }}</template>
      </el-table-column>
      <el-table-column label="改道" width="75">
        <template #default="{ row }">
          <el-tag v-if="row.rerouteCount > 0" size="small" type="warning">{{ row.rerouteCount }}</el-tag>
          <span v-else>0</span>
        </template>
      </el-table-column>
      <el-table-column prop="errorCode" label="故障码" width="130">
        <template #default="{ row }">
          <span v-if="row.errorCode" class="err-code">{{ row.errorCode }}</span>
          <span v-else>--</span>
        </template>
      </el-table-column>
      <el-table-column label="创建时间" width="165">
        <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
      </el-table-column>
      <el-table-column label="操作" width="175" fixed="right">
        <template #default="{ row }">
          <el-button
            size="small"
            link
            type="primary"
            :data-testid="`detail-task-${row.id}`"
            @click="openDetail(row)"
          >
            详情/时间线
          </el-button>
          <el-button
            v-if="canRequeue(row)"
            size="small"
            link
            type="danger"
            :loading="requeueingId === row.id"
            :data-testid="`requeue-task-${row.id}`"
            @click="handleRequeue(row)"
          >
            重新下发
          </el-button>
        </template>
      </el-table-column>
    </el-table>

    <TaskDetailDrawer
      v-model="drawerOpen"
      :task="selectedTask"
      :all-tasks="tasks"
      @select-task="(t) => (selectedTask = t)"
    />
  </div>
</template>

<style scoped>
.page-container {
  padding: 16px;
  display: flex;
  flex-direction: column;
  gap: 14px;
}
.toolbar-card {
  display: flex;
  justify-content: space-between;
  align-items: center;
  flex-wrap: wrap;
  gap: 10px;
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 12px 14px;
}
.filters {
  display: flex;
  gap: 10px;
  flex-wrap: wrap;
}
.err-code {
  color: #dc2626;
  font-weight: 600;
}
</style>
```

- [ ] **Step 4: 运行测试与类型检查确认通过**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/TasksView.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }
```
Expected: PASS

- [ ] **Step 5: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/components/tasks/TaskDetailDrawer.vue WcsDemoSolution/src/WcsDemo.Web/src/views/TasksView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/TasksView.spec.ts
git commit -m "feat(web): 实现任务中心、失败重发与清障恢复时间线抽屉"
```

---

### Task 8: 业务单据管理页（入库单 + 出库单 + 移库单）

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/InboundOrdersView.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/OutboundOrdersView.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/MoveOrdersView.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/OrdersViews.spec.ts`

**Interfaces:**
- Consumes: `src/api/orders.ts`、`src/api/items.ts`、`src/api/locations.ts`、`src/api/inventory.ts`、`src/composables/useAuth.ts`、`src/utils/formatters.ts`
- Produces:
  - `InboundOrdersView.vue`（挂载于 `/business/inbound`）
  - `OutboundOrdersView.vue`（挂载于 `/business/outbound`）
  - `MoveOrdersView.vue`（挂载于 `/business/moves`）

- [ ] **Step 1: 编写 `OrdersViews.spec.ts` 失败测试**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/OrdersViews.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus, { ElMessageBox } from 'element-plus'
import InboundOrdersView from '@/views/InboundOrdersView.vue'
import OutboundOrdersView from '@/views/OutboundOrdersView.vue'
import MoveOrdersView from '@/views/MoveOrdersView.vue'
import { useAuthStore } from '@/stores/auth'
import * as ordersApi from '@/api/orders'
import * as itemsApi from '@/api/items'
import * as locationsApi from '@/api/locations'
import * as inventoryApi from '@/api/inventory'

vi.mock('@/api/orders', () => ({
  listInboundOrdersApi: vi.fn(),
  createInboundOrderApi: vi.fn(),
  receiveInboundOrderApi: vi.fn(),
  cancelInboundOrderApi: vi.fn(),
  listOutboundOrdersApi: vi.fn(),
  createOutboundOrderApi: vi.fn(),
  allocateOutboundOrderApi: vi.fn(),
  pickOutboundOrderApi: vi.fn(),
  cancelOutboundOrderApi: vi.fn(),
  listMoveOrdersApi: vi.fn(),
  createMoveOrderApi: vi.fn(),
}))
vi.mock('@/api/items', () => ({
  listItemsApi: vi.fn(),
  createItemApi: vi.fn(),
}))
vi.mock('@/api/locations', () => ({
  listLocationsApi: vi.fn(),
}))
vi.mock('@/api/inventory', () => ({
  listContainersApi: vi.fn(),
}))

function setOperator() {
  const auth = useAuthStore()
  auth.setSession({
    token: 'jwt-op',
    expiresAt: new Date(Date.now() + 3600_000).toISOString(),
    user: { id: '2', userName: 'op1', displayName: '操作员', isActive: true, roles: ['Operator'] },
  })
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/business/inbound', component: InboundOrdersView },
      { path: '/business/outbound', component: OutboundOrdersView },
      { path: '/business/moves', component: MoveOrdersView },
      { path: '/operations/tasks', name: 'Tasks', component: { template: '<div />' } },
    ],
  })
}

describe('业务单据管理页（入库 / 出库 / 移库）', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
    setOperator()
    vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
    vi.mocked(itemsApi.listItemsApi).mockResolvedValue([
      { id: 1, sku: 'SKU-001', name: '标准料箱', specification: '40x30' },
    ])
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 11, code: 'R1-C01-L1', row: 1, column: 1, layer: 1, status: 'Occupied' },
      { id: 12, code: 'R1-C02-L2', row: 1, column: 2, layer: 2, status: 'Free' },
    ])
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([
      {
        id: 21,
        barcode: 'CNT-021',
        itemId: 1,
        sku: 'SKU-001',
        itemName: '标准料箱',
        quantity: 10,
        status: 'InStock',
        locationId: 11,
        locationCode: 'R1-C01-L1',
        row: 1,
        column: 1,
        layer: 1,
        stagingBufferId: null,
        originalLocationId: null,
        stagedByTaskId: null,
      },
    ])
  })

  it('InboundOrdersView 支持收货确认流转', async () => {
    vi.mocked(ordersApi.listInboundOrdersApi).mockResolvedValue([
      {
        id: 1,
        orderNo: 'IN-20261130-001',
        status: 'Created',
        createdAt: '2026-11-30T10:00:00Z',
        lines: [{ id: 10, itemId: 1, quantity: 5, targetLocationId: null }],
      },
    ])
    vi.mocked(ordersApi.receiveInboundOrderApi).mockResolvedValue({
      id: 1,
      orderNo: 'IN-20261130-001',
      status: 'Receiving',
      createdAt: '2026-11-30T10:00:00Z',
      lines: [{ id: 10, itemId: 1, quantity: 5, targetLocationId: 12 }],
    })

    const router = makeRouter()
    const wrapper = mount(InboundOrdersView, {
      global: { plugins: [ElementPlus, router], stubs: { teleport: true } },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('IN-20261130-001')
    await wrapper.get('[data-testid="receive-IN-20261130-001"]').trigger('click')
    await flushPromises()
    expect(ordersApi.receiveInboundOrderApi).toHaveBeenCalledWith('IN-20261130-001')
  })

  it('OutboundOrdersView 支持整托分配与开始拣货流转', async () => {
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([
      {
        id: 2,
        orderNo: 'OUT-001',
        status: 'Created',
        createdAt: '2026-11-30T10:00:00Z',
        lines: [{ id: 20, itemId: 1, quantity: 10, containerId: null, sourceLocationId: null }],
      },
      {
        id: 3,
        orderNo: 'OUT-002',
        status: 'Allocated',
        createdAt: '2026-11-30T10:01:00Z',
        lines: [{ id: 21, itemId: 1, quantity: 10, containerId: 21, sourceLocationId: 11 }],
      },
    ])
    vi.mocked(ordersApi.allocateOutboundOrderApi).mockResolvedValue({
      id: 2,
      orderNo: 'OUT-001',
      status: 'Allocated',
      createdAt: '2026-11-30T10:00:00Z',
      lines: [],
    })
    vi.mocked(ordersApi.pickOutboundOrderApi).mockResolvedValue({
      id: 3,
      orderNo: 'OUT-002',
      status: 'Picking',
      createdAt: '2026-11-30T10:01:00Z',
      lines: [],
    })

    const router = makeRouter()
    const wrapper = mount(OutboundOrdersView, {
      global: { plugins: [ElementPlus, router], stubs: { teleport: true } },
    })
    await flushPromises()

    await wrapper.get('[data-testid="allocate-OUT-001"]').trigger('click')
    await flushPromises()
    expect(ordersApi.allocateOutboundOrderApi).toHaveBeenCalledWith('OUT-001')

    await wrapper.get('[data-testid="pick-OUT-002"]').trigger('click')
    await flushPromises()
    expect(ordersApi.pickOutboundOrderApi).toHaveBeenCalledWith('OUT-002')
  })

  it('MoveOrdersView 展示业务移库与系统清障标签', async () => {
    vi.mocked(ordersApi.listMoveOrdersApi).mockResolvedValue([
      {
        id: 5,
        orderNo: 'MOV-001',
        status: 'Executing',
        parentTaskId: null,
        createdAt: '2026-11-30T10:00:00Z',
        lines: [
          {
            id: 50,
            containerId: 21,
            sourceLocationId: 11,
            sourceBufferId: null,
            targetLocationId: 12,
            targetBufferId: null,
          },
        ],
      },
      {
        id: 6,
        orderNo: 'MOV-CLR-002',
        status: 'Completed',
        parentTaskId: 100,
        createdAt: '2026-11-30T10:02:00Z',
        lines: [
          {
            id: 51,
            containerId: 21,
            sourceLocationId: 11,
            sourceBufferId: null,
            targetLocationId: null,
            targetBufferId: 1,
          },
        ],
      },
    ])

    const router = makeRouter()
    const wrapper = mount(MoveOrdersView, {
      global: { plugins: [ElementPlus, router], stubs: { teleport: true } },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('MOV-001')
    expect(wrapper.text()).toContain('业务移库')
    expect(wrapper.text()).toContain('清障/恢复')
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/OrdersViews.spec.ts
```
Expected: FAIL

- [ ] **Step 3: 实现 `InboundOrdersView.vue`、`OutboundOrdersView.vue` 与 `MoveOrdersView.vue`**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/InboundOrdersView.vue`：

```vue
<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import {
  cancelInboundOrderApi,
  createInboundOrderApi,
  listInboundOrdersApi,
  receiveInboundOrderApi,
} from '@/api/orders'
import { createItemApi, listItemsApi } from '@/api/items'
import { listLocationsApi } from '@/api/locations'
import { useAuth } from '@/composables/useAuth'
import type { InboundOrderDto, InboundOrderStatus, ItemDto, LocationDto } from '@/types/wms'
import { INBOUND_STATUS_META, formatDateTime } from '@/utils/formatters'

const router = useRouter()
const { isOperatorOrAbove } = useAuth()

const loading = ref(false)
const submitting = ref(false)
const statusFilter = ref<InboundOrderStatus | ''>('')
const orders = ref<InboundOrderDto[]>([])
const items = ref<ItemDto[]>([])
const locations = ref<LocationDto[]>([])

const createDialogOpen = ref(false)
const quickItemDialogOpen = ref(false)
const detailDrawerOpen = ref(false)
const currentOrder = ref<InboundOrderDto | null>(null)

const createForm = reactive({
  orderNo: '',
  lines: [{ itemId: null as number | null, quantity: 10 }],
})

const quickItemForm = reactive({
  sku: '',
  name: '',
  specification: '',
})

const itemMap = computed(() => new Map(items.value.map((i) => [i.id, i])))
const locationMap = computed(() => new Map(locations.value.map((l) => [l.id, l])))

async function loadAll(): Promise<void> {
  loading.value = true
  try {
    const [orderList, itemList, locList] = await Promise.all([
      listInboundOrdersApi(statusFilter.value || null),
      listItemsApi(),
      listLocationsApi(),
    ])
    orders.value = orderList
    items.value = itemList
    locations.value = locList
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载入库单失败')
  } finally {
    loading.value = false
  }
}

function openCreateDialog(): void {
  createForm.orderNo = ''
  createForm.lines = [{ itemId: items.value[0]?.id ?? null, quantity: 10 }]
  createDialogOpen.value = true
}

function addLine(): void {
  createForm.lines.push({ itemId: items.value[0]?.id ?? null, quantity: 1 })
}

function removeLine(index: number): void {
  if (createForm.lines.length <= 1) return
  createForm.lines.splice(index, 1)
}

async function handleCreate(): Promise<void> {
  const validLines = createForm.lines.filter((l) => l.itemId != null && l.quantity > 0)
  if (validLines.length !== createForm.lines.length || validLines.length === 0) {
    ElMessage.warning('请为每条明细选择物料并填写大于 0 的数量')
    return
  }
  submitting.value = true
  try {
    await createInboundOrderApi({
      orderNo: createForm.orderNo.trim() || null,
      lines: validLines.map((l) => ({ itemId: l.itemId!, quantity: l.quantity })),
    })
    ElMessage.success('入库单创建成功')
    createDialogOpen.value = false
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '创建入库单失败')
  } finally {
    submitting.value = false
  }
}

async function handleQuickCreateItem(): Promise<void> {
  if (!quickItemForm.sku.trim() || !quickItemForm.name.trim()) {
    ElMessage.warning('请填写 SKU 与物料名称')
    return
  }
  try {
    const created = await createItemApi({
      sku: quickItemForm.sku.trim(),
      name: quickItemForm.name.trim(),
      specification: quickItemForm.specification.trim() || null,
    })
    items.value = [...items.value, created]
    if (createForm.lines[0] && createForm.lines[0].itemId == null) {
      createForm.lines[0].itemId = created.id
    }
    quickItemForm.sku = ''
    quickItemForm.name = ''
    quickItemForm.specification = ''
    quickItemDialogOpen.value = false
    ElMessage.success(`物料 ${created.sku} 创建成功`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '创建物料失败')
  }
}

async function handleReceive(order: InboundOrderDto): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `确认对入库单 ${order.orderNo} 开始收货？系统将自动分配库位、校验可达性并下发搬运任务。`,
      '收货确认',
      { type: 'info' },
    )
  } catch {
    return
  }
  try {
    await receiveInboundOrderApi(order.orderNo)
    ElMessage.success(`入库单 ${order.orderNo} 已开始收货并生成任务`)
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '收货失败')
  }
}

async function handleCancel(order: InboundOrderDto): Promise<void> {
  try {
    await ElMessageBox.confirm(`确认取消入库单 ${order.orderNo}？`, '取消确认', { type: 'warning' })
  } catch {
    return
  }
  try {
    await cancelInboundOrderApi(order.orderNo)
    ElMessage.success(`入库单 ${order.orderNo} 已取消`)
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '取消失败')
  }
}

function openDetail(order: InboundOrderDto): void {
  currentOrder.value = order
  detailDrawerOpen.value = true
}

function itemDisplay(itemId: number): string {
  const item = itemMap.value.get(itemId)
  return item ? `${item.sku} - ${item.name}` : `物料 #${itemId}`
}

function locationDisplay(locationId: number | null): string {
  if (!locationId) return '--'
  return locationMap.value.get(locationId)?.code ?? `库位 #${locationId}`
}

onMounted(() => void loadAll())
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="filters">
        <el-select v-model="statusFilter" clearable placeholder="全部状态" style="width: 140px" @change="loadAll">
          <el-option v-for="(meta, key) in INBOUND_STATUS_META" :key="key" :label="meta.label" :value="key" />
        </el-select>
      </div>
      <div class="actions">
        <el-button v-if="isOperatorOrAbove" type="primary" :icon="Plus" @click="openCreateDialog">
          新建入库单
        </el-button>
        <el-button :icon="Refresh" :loading="loading" @click="loadAll">刷新</el-button>
      </div>
    </div>

    <el-table v-loading="loading" :data="orders" border stripe>
      <el-table-column prop="orderNo" label="入库单号" width="180" />
      <el-table-column label="状态" width="110">
        <template #default="{ row }">
          <el-tag size="small" :type="INBOUND_STATUS_META[row.status as InboundOrderStatus].type">
            {{ INBOUND_STATUS_META[row.status as InboundOrderStatus].label }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="明细汇总" min-width="240">
        <template #default="{ row }">
          {{ row.lines.map((l: { itemId: number; quantity: number }) => `${itemDisplay(l.itemId)} × ${l.quantity}`).join('；') }}
        </template>
      </el-table-column>
      <el-table-column label="创建时间" width="170">
        <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
      </el-table-column>
      <el-table-column label="操作" width="240" fixed="right">
        <template #default="{ row }">
          <el-button size="small" link type="primary" @click="openDetail(row)">详情</el-button>
          <el-button
            v-if="isOperatorOrAbove && row.status === 'Created'"
            size="small"
            link
            type="success"
            :data-testid="`receive-${row.orderNo}`"
            @click="handleReceive(row)"
          >
            收货确认
          </el-button>
          <el-button
            v-if="isOperatorOrAbove && (row.status === 'Created' || row.status === 'Receiving')"
            size="small"
            link
            type="danger"
            @click="handleCancel(row)"
          >
            取消
          </el-button>
          <el-button
            size="small"
            link
            @click="router.push({ name: 'Tasks', query: { orderNo: row.orderNo } })"
          >
            关联任务
          </el-button>
        </template>
      </el-table-column>
    </el-table>

    <el-dialog v-model="createDialogOpen" title="新建入库单" width="600px" destroy-on-close>
      <el-form label-width="95px">
        <el-form-item label="自定义单号">
          <el-input v-model="createForm.orderNo" placeholder="留空自动生成 IN-..." />
        </el-form-item>
        <el-form-item label="入库明细">
          <div class="lines-editor">
            <div v-for="(line, idx) in createForm.lines" :key="idx" class="line-row">
              <el-select v-model="line.itemId" placeholder="选择物料 SKU" style="flex: 1">
                <el-option
                  v-for="item in items"
                  :key="item.id"
                  :label="`${item.sku} - ${item.name}`"
                  :value="item.id"
                />
              </el-select>
              <el-input-number v-model="line.quantity" :min="1" :max="10000" style="width: 120px" />
              <el-button link type="danger" :disabled="createForm.lines.length <= 1" @click="removeLine(idx)">
                删除
              </el-button>
            </div>
            <div class="line-tools">
              <el-button size="small" plain @click="addLine">+ 添加明细行</el-button>
              <el-button size="small" link type="primary" @click="quickItemDialogOpen = true">
                没有目标物料？快捷新建物料
              </el-button>
            </div>
          </div>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="createDialogOpen = false">取消</el-button>
        <el-button type="primary" :loading="submitting" @click="handleCreate">创建入库单</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="quickItemDialogOpen" title="快捷新建物料" width="420px" destroy-on-close>
      <el-form label-width="80px">
        <el-form-item label="SKU"><el-input v-model="quickItemForm.sku" placeholder="如 SKU-1001" /></el-form-item>
        <el-form-item label="名称"><el-input v-model="quickItemForm.name" placeholder="如 精密轴承" /></el-form-item>
        <el-form-item label="规格"><el-input v-model="quickItemForm.specification" placeholder="可选" /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="quickItemDialogOpen = false">取消</el-button>
        <el-button type="primary" @click="handleQuickCreateItem">保存物料</el-button>
      </template>
    </el-dialog>

    <el-drawer v-model="detailDrawerOpen" :title="currentOrder ? `入库单：${currentOrder.orderNo}` : '入库单详情'" size="520px">
      <template v-if="currentOrder">
        <el-descriptions :column="2" border size="small" style="margin-bottom: 14px">
          <el-descriptions-item label="单号">{{ currentOrder.orderNo }}</el-descriptions-item>
          <el-descriptions-item label="状态">{{ INBOUND_STATUS_META[currentOrder.status].label }}</el-descriptions-item>
          <el-descriptions-item label="创建时间" :span="2">{{ formatDateTime(currentOrder.createdAt) }}</el-descriptions-item>
        </el-descriptions>
        <el-table :data="currentOrder.lines" border size="small">
          <el-table-column label="物料">
            <template #default="{ row }">{{ itemDisplay(row.itemId) }}</template>
          </el-table-column>
          <el-table-column prop="quantity" label="数量" width="80" />
          <el-table-column label="分配目标库位" width="130">
            <template #default="{ row }">{{ locationDisplay(row.targetLocationId) }}</template>
          </el-table-column>
        </el-table>
      </template>
    </el-drawer>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; display: flex; flex-direction: column; gap: 14px; }
.toolbar-card { display: flex; justify-content: space-between; align-items: center; background: var(--wcs-surface); border: 1px solid var(--wcs-border); border-radius: 8px; padding: 12px 14px; }
.filters, .actions { display: flex; gap: 10px; align-items: center; }
.lines-editor { width: 100%; display: flex; flex-direction: column; gap: 8px; }
.line-row { display: flex; gap: 8px; align-items: center; }
.line-tools { display: flex; justify-content: space-between; align-items: center; }
</style>
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/OutboundOrdersView.vue`：

```vue
<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import {
  allocateOutboundOrderApi,
  cancelOutboundOrderApi,
  createOutboundOrderApi,
  listOutboundOrdersApi,
  pickOutboundOrderApi,
} from '@/api/orders'
import { listItemsApi } from '@/api/items'
import { listLocationsApi } from '@/api/locations'
import { listContainersApi } from '@/api/inventory'
import { useAuth } from '@/composables/useAuth'
import type {
  ContainerViewDto,
  ItemDto,
  LocationDto,
  OutboundOrderDto,
  OutboundOrderStatus,
} from '@/types/wms'
import { OUTBOUND_STATUS_META, formatDateTime } from '@/utils/formatters'

const router = useRouter()
const { isOperatorOrAbove } = useAuth()

const loading = ref(false)
const submitting = ref(false)
const statusFilter = ref<OutboundOrderStatus | ''>('')
const orders = ref<OutboundOrderDto[]>([])
const items = ref<ItemDto[]>([])
const locations = ref<LocationDto[]>([])
const containers = ref<ContainerViewDto[]>([])

const createDialogOpen = ref(false)
const detailDrawerOpen = ref(false)
const currentOrder = ref<OutboundOrderDto | null>(null)

const createForm = reactive({
  orderNo: '',
  lines: [{ itemId: null as number | null, quantity: 10 }],
})

const itemMap = computed(() => new Map(items.value.map((i) => [i.id, i])))
const locationMap = computed(() => new Map(locations.value.map((l) => [l.id, l])))
const containerMap = computed(() => new Map(containers.value.map((c) => [c.id, c])))

async function loadAll(): Promise<void> {
  loading.value = true
  try {
    const [orderList, itemList, locList, containerList] = await Promise.all([
      listOutboundOrdersApi(statusFilter.value || null),
      listItemsApi(),
      listLocationsApi(),
      listContainersApi(),
    ])
    orders.value = orderList
    items.value = itemList
    locations.value = locList
    containers.value = containerList
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载出库单失败')
  } finally {
    loading.value = false
  }
}

function openCreateDialog(): void {
  createForm.orderNo = ''
  createForm.lines = [{ itemId: items.value[0]?.id ?? null, quantity: 10 }]
  createDialogOpen.value = true
}

function addLine(): void {
  createForm.lines.push({ itemId: items.value[0]?.id ?? null, quantity: 1 })
}

function removeLine(index: number): void {
  if (createForm.lines.length <= 1) return
  createForm.lines.splice(index, 1)
}

async function handleCreate(): Promise<void> {
  const validLines = createForm.lines.filter((l) => l.itemId != null && l.quantity > 0)
  if (validLines.length !== createForm.lines.length || validLines.length === 0) {
    ElMessage.warning('请完整选择物料并填写大于 0 的数量')
    return
  }
  submitting.value = true
  try {
    await createOutboundOrderApi({
      orderNo: createForm.orderNo.trim() || null,
      lines: validLines.map((l) => ({ itemId: l.itemId!, quantity: l.quantity })),
    })
    ElMessage.success('出库单创建成功')
    createDialogOpen.value = false
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '创建出库单失败')
  } finally {
    submitting.value = false
  }
}

async function handleAllocate(order: OutboundOrderDto): Promise<void> {
  try {
    await allocateOutboundOrderApi(order.orderNo)
    ElMessage.success(`出库单 ${order.orderNo} 整托分配完成`)
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '整托分配失败')
  }
}

async function handlePick(order: OutboundOrderDto): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `确认对出库单 ${order.orderNo} 开始拣货？若源库位受阻系统将自动编排清障移库。`,
      '开始拣货确认',
      { type: 'info' },
    )
  } catch {
    return
  }
  try {
    await pickOutboundOrderApi(order.orderNo)
    ElMessage.success(`出库单 ${order.orderNo} 已开始拣货并生成出库任务`)
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '开始拣货失败')
  }
}

async function handleCancel(order: OutboundOrderDto): Promise<void> {
  try {
    await ElMessageBox.confirm(`确认取消出库单 ${order.orderNo}？`, '取消确认', { type: 'warning' })
  } catch {
    return
  }
  try {
    await cancelOutboundOrderApi(order.orderNo)
    ElMessage.success(`出库单 ${order.orderNo} 已取消`)
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '取消出库单失败')
  }
}

function itemDisplay(itemId: number): string {
  const item = itemMap.value.get(itemId)
  return item ? `${item.sku} - ${item.name}` : `物料 #${itemId}`
}

function containerDisplay(containerId: number | null): string {
  if (!containerId) return '--'
  return containerMap.value.get(containerId)?.barcode ?? `容器 #${containerId}`
}

function locationDisplay(locationId: number | null): string {
  if (!locationId) return '--'
  return locationMap.value.get(locationId)?.code ?? `库位 #${locationId}`
}

onMounted(() => void loadAll())
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="filters">
        <el-select v-model="statusFilter" clearable placeholder="全部状态" style="width: 140px" @change="loadAll">
          <el-option v-for="(meta, key) in OUTBOUND_STATUS_META" :key="key" :label="meta.label" :value="key" />
        </el-select>
      </div>
      <div class="actions">
        <el-button v-if="isOperatorOrAbove" type="primary" :icon="Plus" @click="openCreateDialog">
          新建出库单
        </el-button>
        <el-button :icon="Refresh" :loading="loading" @click="loadAll">刷新</el-button>
      </div>
    </div>

    <el-table v-loading="loading" :data="orders" border stripe>
      <el-table-column prop="orderNo" label="出库单号" width="180" />
      <el-table-column label="状态" width="110">
        <template #default="{ row }">
          <el-tag size="small" :type="OUTBOUND_STATUS_META[row.status as OutboundOrderStatus].type">
            {{ OUTBOUND_STATUS_META[row.status as OutboundOrderStatus].label }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="明细汇总" min-width="240">
        <template #default="{ row }">
          {{ row.lines.map((l: { itemId: number; quantity: number }) => `${itemDisplay(l.itemId)} × ${l.quantity}`).join('；') }}
        </template>
      </el-table-column>
      <el-table-column label="创建时间" width="170">
        <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
      </el-table-column>
      <el-table-column label="操作" width="280" fixed="right">
        <template #default="{ row }">
          <el-button size="small" link type="primary" @click="currentOrder = row; detailDrawerOpen = true">
            详情
          </el-button>
          <el-button
            v-if="isOperatorOrAbove && row.status === 'Created'"
            size="small"
            link
            type="warning"
            :data-testid="`allocate-${row.orderNo}`"
            @click="handleAllocate(row)"
          >
            整托分配
          </el-button>
          <el-button
            v-if="isOperatorOrAbove && row.status === 'Allocated'"
            size="small"
            link
            type="success"
            :data-testid="`pick-${row.orderNo}`"
            @click="handlePick(row)"
          >
            开始拣货
          </el-button>
          <el-button
            v-if="isOperatorOrAbove && (row.status === 'Created' || row.status === 'Allocated' || row.status === 'Picking')"
            size="small"
            link
            type="danger"
            @click="handleCancel(row)"
          >
            取消
          </el-button>
          <el-button
            size="small"
            link
            @click="router.push({ name: 'Tasks', query: { orderNo: row.orderNo } })"
          >
            关联任务
          </el-button>
        </template>
      </el-table-column>
    </el-table>

    <el-dialog v-model="createDialogOpen" title="新建出库单（整托匹配）" width="580px" destroy-on-close>
      <el-form label-width="95px">
        <el-form-item label="自定义单号">
          <el-input v-model="createForm.orderNo" placeholder="留空自动生成 OUT-..." />
        </el-form-item>
        <el-form-item label="出库明细">
          <div class="lines-editor">
            <div v-for="(line, idx) in createForm.lines" :key="idx" class="line-row">
              <el-select v-model="line.itemId" placeholder="选择物料 SKU" style="flex: 1">
                <el-option
                  v-for="item in items"
                  :key="item.id"
                  :label="`${item.sku} - ${item.name}`"
                  :value="item.id"
                />
              </el-select>
              <el-input-number v-model="line.quantity" :min="1" :max="10000" style="width: 120px" />
              <el-button link type="danger" :disabled="createForm.lines.length <= 1" @click="removeLine(idx)">
                删除
              </el-button>
            </div>
            <el-button size="small" plain style="align-self: flex-start" @click="addLine">+ 添加明细行</el-button>
          </div>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="createDialogOpen = false">取消</el-button>
        <el-button type="primary" :loading="submitting" @click="handleCreate">创建出库单</el-button>
      </template>
    </el-dialog>

    <el-drawer v-model="detailDrawerOpen" :title="currentOrder ? `出库单：${currentOrder.orderNo}` : '出库单详情'" size="560px">
      <template v-if="currentOrder">
        <el-descriptions :column="2" border size="small" style="margin-bottom: 14px">
          <el-descriptions-item label="单号">{{ currentOrder.orderNo }}</el-descriptions-item>
          <el-descriptions-item label="状态">{{ OUTBOUND_STATUS_META[currentOrder.status].label }}</el-descriptions-item>
          <el-descriptions-item label="创建时间" :span="2">{{ formatDateTime(currentOrder.createdAt) }}</el-descriptions-item>
        </el-descriptions>
        <el-table :data="currentOrder.lines" border size="small">
          <el-table-column label="物料">
            <template #default="{ row }">{{ itemDisplay(row.itemId) }}</template>
          </el-table-column>
          <el-table-column prop="quantity" label="数量" width="75" />
          <el-table-column label="分配容器" width="120">
            <template #default="{ row }">{{ containerDisplay(row.containerId) }}</template>
          </el-table-column>
          <el-table-column label="源库位" width="115">
            <template #default="{ row }">{{ locationDisplay(row.sourceLocationId) }}</template>
          </el-table-column>
        </el-table>
      </template>
    </el-drawer>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; display: flex; flex-direction: column; gap: 14px; }
.toolbar-card { display: flex; justify-content: space-between; align-items: center; background: var(--wcs-surface); border: 1px solid var(--wcs-border); border-radius: 8px; padding: 12px 14px; }
.filters, .actions { display: flex; gap: 10px; align-items: center; }
.lines-editor { width: 100%; display: flex; flex-direction: column; gap: 8px; }
.line-row { display: flex; gap: 8px; align-items: center; }
</style>
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/MoveOrdersView.vue`：

```vue
<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import { createMoveOrderApi, listMoveOrdersApi } from '@/api/orders'
import { listContainersApi } from '@/api/inventory'
import { listLocationsApi } from '@/api/locations'
import { useAuth } from '@/composables/useAuth'
import type { ContainerViewDto, LocationDto, MoveOrderDto, MoveOrderStatus } from '@/types/wms'
import { MOVE_STATUS_META, formatDateTime } from '@/utils/formatters'

const router = useRouter()
const { isOperatorOrAbove } = useAuth()

const loading = ref(false)
const submitting = ref(false)
const statusFilter = ref<MoveOrderStatus | ''>('')
const orders = ref<MoveOrderDto[]>([])
const containers = ref<ContainerViewDto[]>([])
const locations = ref<LocationDto[]>([])

const createDialogOpen = ref(false)
const detailDrawerOpen = ref(false)
const currentOrder = ref<MoveOrderDto | null>(null)

const createForm = reactive({
  containerId: null as number | null,
  targetLocationId: null as number | null,
})

const inStockContainers = computed(() =>
  containers.value.filter((c) => c.status === 'InStock' && c.locationId != null),
)
const freeLocations = computed(() => locations.value.filter((l) => l.status === 'Free'))
const containerMap = computed(() => new Map(containers.value.map((c) => [c.id, c])))
const locationMap = computed(() => new Map(locations.value.map((l) => [l.id, l])))

const moveTypeHint = computed(() => {
  const container = createForm.containerId ? containerMap.value.get(createForm.containerId) : null
  const target = createForm.targetLocationId ? locationMap.value.get(createForm.targetLocationId) : null
  if (!container || !target || container.layer == null) return ''
  return container.layer === target.layer ? '同层移库（穿梭车直达）' : `跨层移库（L${container.layer} → L${target.layer}，经提升机换层）`
})

async function loadAll(): Promise<void> {
  loading.value = true
  try {
    const [orderList, containerList, locList] = await Promise.all([
      listMoveOrdersApi(statusFilter.value || null),
      listContainersApi(),
      listLocationsApi(),
    ])
    orders.value = orderList
    containers.value = containerList
    locations.value = locList
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载移库单失败')
  } finally {
    loading.value = false
  }
}

function openCreateDialog(): void {
  createForm.containerId = inStockContainers.value[0]?.id ?? null
  createForm.targetLocationId = freeLocations.value[0]?.id ?? null
  createDialogOpen.value = true
}

async function handleCreate(): Promise<void> {
  if (!createForm.containerId || !createForm.targetLocationId) {
    ElMessage.warning('请选择源在库容器与目标空闲库位')
    return
  }
  submitting.value = true
  try {
    const created = await createMoveOrderApi({
      containerId: createForm.containerId,
      targetLocationId: createForm.targetLocationId,
    })
    ElMessage.success(`移库单 ${created.orderNo} 已创建并启动`)
    createDialogOpen.value = false
    await loadAll()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '创建移库单失败')
  } finally {
    submitting.value = false
  }
}

function formatEndpoint(locationId: number | null, bufferId: number | null): string {
  if (locationId != null) return locationMap.value.get(locationId)?.code ?? `库位 #${locationId}`
  if (bufferId != null) return `缓冲位 #${bufferId}`
  return '--'
}

function formatContainer(containerId: number): string {
  const c = containerMap.value.get(containerId)
  return c ? `${c.barcode} (${c.sku})` : `容器 #${containerId}`
}

onMounted(() => void loadAll())
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="filters">
        <el-select v-model="statusFilter" clearable placeholder="全部状态" style="width: 140px" @change="loadAll">
          <el-option v-for="(meta, key) in MOVE_STATUS_META" :key="key" :label="meta.label" :value="key" />
        </el-select>
      </div>
      <div class="actions">
        <el-button v-if="isOperatorOrAbove" type="primary" :icon="Plus" @click="openCreateDialog">
          新建业务移库单
        </el-button>
        <el-button :icon="Refresh" :loading="loading" @click="loadAll">刷新</el-button>
      </div>
    </div>

    <el-table v-loading="loading" :data="orders" border stripe>
      <el-table-column prop="orderNo" label="移库单号" width="180" />
      <el-table-column label="来源类型" width="115">
        <template #default="{ row }">
          <el-tag size="small" :type="row.parentTaskId ? 'warning' : 'primary'" effect="plain">
            {{ row.parentTaskId ? '清障/恢复' : '业务移库' }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="状态" width="105">
        <template #default="{ row }">
          <el-tag size="small" :type="MOVE_STATUS_META[row.status as MoveOrderStatus].type">
            {{ MOVE_STATUS_META[row.status as MoveOrderStatus].label }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="移库路径" min-width="240">
        <template #default="{ row }">
          <div v-for="line in row.lines" :key="line.id">
            {{ formatContainer(line.containerId) }}：
            {{ formatEndpoint(line.sourceLocationId, line.sourceBufferId) }} →
            {{ formatEndpoint(line.targetLocationId, line.targetBufferId) }}
          </div>
        </template>
      </el-table-column>
      <el-table-column label="关联父任务" width="110">
        <template #default="{ row }">{{ row.parentTaskId ? `#${row.parentTaskId}` : '--' }}</template>
      </el-table-column>
      <el-table-column label="创建时间" width="170">
        <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
      </el-table-column>
      <el-table-column label="操作" width="160" fixed="right">
        <template #default="{ row }">
          <el-button size="small" link type="primary" @click="currentOrder = row; detailDrawerOpen = true">
            详情
          </el-button>
          <el-button
            size="small"
            link
            @click="router.push({ name: 'Tasks', query: { orderNo: row.orderNo } })"
          >
            关联任务
          </el-button>
        </template>
      </el-table-column>
    </el-table>

    <el-dialog v-model="createDialogOpen" title="新建业务移库单" width="540px" destroy-on-close>
      <el-form label-width="110px">
        <el-form-item label="源在库容器">
          <el-select v-model="createForm.containerId" filterable placeholder="选择在库容器" style="width: 100%">
            <el-option
              v-for="c in inStockContainers"
              :key="c.id"
              :label="`${c.barcode} | ${c.sku} × ${c.quantity} | 当前 ${c.locationCode}`"
              :value="c.id"
            />
          </el-select>
        </el-form-item>
        <el-form-item label="目标空闲库位">
          <el-select v-model="createForm.targetLocationId" filterable placeholder="选择目标空闲库位" style="width: 100%">
            <el-option
              v-for="loc in freeLocations"
              :key="loc.id"
              :label="`${loc.code}（第 ${loc.layer} 层）`"
              :value="loc.id"
            />
          </el-select>
        </el-form-item>
        <el-alert v-if="moveTypeHint" :title="moveTypeHint" type="info" :closable="false" show-icon />
      </el-form>
      <template #footer>
        <el-button @click="createDialogOpen = false">取消</el-button>
        <el-button type="primary" :loading="submitting" @click="handleCreate">创建并启动移库</el-button>
      </template>
    </el-dialog>

    <el-drawer v-model="detailDrawerOpen" :title="currentOrder ? `移库单：${currentOrder.orderNo}` : '移库单详情'" size="540px">
      <template v-if="currentOrder">
        <el-descriptions :column="2" border size="small" style="margin-bottom: 14px">
          <el-descriptions-item label="单号">{{ currentOrder.orderNo }}</el-descriptions-item>
          <el-descriptions-item label="状态">{{ MOVE_STATUS_META[currentOrder.status].label }}</el-descriptions-item>
          <el-descriptions-item label="关联父任务">{{ currentOrder.parentTaskId ? `#${currentOrder.parentTaskId}` : '业务主动发起' }}</el-descriptions-item>
          <el-descriptions-item label="创建时间">{{ formatDateTime(currentOrder.createdAt) }}</el-descriptions-item>
        </el-descriptions>
        <el-table :data="currentOrder.lines" border size="small">
          <el-table-column label="容器">
            <template #default="{ row }">{{ formatContainer(row.containerId) }}</template>
          </el-table-column>
          <el-table-column label="起点">
            <template #default="{ row }">{{ formatEndpoint(row.sourceLocationId, row.sourceBufferId) }}</template>
          </el-table-column>
          <el-table-column label="终点">
            <template #default="{ row }">{{ formatEndpoint(row.targetLocationId, row.targetBufferId) }}</template>
          </el-table-column>
        </el-table>
      </template>
    </el-drawer>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; display: flex; flex-direction: column; gap: 14px; }
.toolbar-card { display: flex; justify-content: space-between; align-items: center; background: var(--wcs-surface); border: 1px solid var(--wcs-border); border-radius: 8px; padding: 12px 14px; }
.filters, .actions { display: flex; gap: 10px; align-items: center; }
</style>
```

- [ ] **Step 4: 运行测试与类型检查确认通过**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/OrdersViews.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }
```
Expected: PASS

- [ ] **Step 5: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/views/InboundOrdersView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/OutboundOrdersView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/MoveOrdersView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/OrdersViews.spec.ts
git commit -m "feat(web): 实现入库单、出库单与移库单管理页面"
```

---

### Task 9: 库存查询、库位启禁用与物料维护页（`InventoryView`）

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/InventoryView.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/InventoryView.spec.ts`

**Interfaces:**
- Consumes: `src/api/inventory.ts`、`src/api/locations.ts`、`src/api/items.ts`、`src/composables/useAuth.ts`、`src/utils/formatters.ts`
- Produces: `InventoryView.vue`（挂载于 `/business/inventory`，包含「在库容器」「库存流水」「库位管理」「物料主数据」4 个子标签页）

- [ ] **Step 1: 编写 `InventoryView.spec.ts` 失败测试**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/InventoryView.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import InventoryView from '@/views/InventoryView.vue'
import { useAuthStore } from '@/stores/auth'
import * as inventoryApi from '@/api/inventory'
import * as locationsApi from '@/api/locations'
import * as itemsApi from '@/api/items'

vi.mock('@/api/inventory', () => ({
  listContainersApi: vi.fn(),
  listInventoryTransactionsApi: vi.fn(),
}))
vi.mock('@/api/locations', () => ({
  listLocationsApi: vi.fn(),
  enableLocationApi: vi.fn(),
  disableLocationApi: vi.fn(),
}))
vi.mock('@/api/items', () => ({
  listItemsApi: vi.fn(),
  createItemApi: vi.fn(),
  updateItemApi: vi.fn(),
}))

describe('InventoryView 库存、流水、库位与物料管理页', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()

    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-op',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'op1', displayName: '操作员', isActive: true, roles: ['Operator'] },
    })
  })

  it('展示容器与清障暂存信息，并支持库位禁用操作', async () => {
    vi.mocked(inventoryApi.listContainersApi).mockResolvedValue([
      {
        id: 1,
        barcode: 'CNT-STAGED-1',
        itemId: 1,
        sku: 'SKU-01',
        itemName: '核心部件',
        quantity: 8,
        status: 'Staged',
        locationId: null,
        locationCode: null,
        row: null,
        column: null,
        layer: null,
        stagingBufferId: 2,
        originalLocationId: 10,
        stagedByTaskId: 88,
      },
    ])
    vi.mocked(inventoryApi.listInventoryTransactionsApi).mockResolvedValue([
      {
        id: 1,
        type: 'Clearance',
        itemId: 1,
        sku: 'SKU-01',
        itemName: '核心部件',
        quantity: 8,
        containerId: 1,
        containerBarcode: 'CNT-STAGED-1',
        fromLocationId: 10,
        fromLocationCode: 'R1-C02-L1',
        toLocationId: null,
        toLocationCode: null,
        fromBufferId: null,
        toBufferId: 2,
        orderNo: 'MOV-88',
        occurredAt: '2026-11-30T10:00:00Z',
      },
    ])
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 10, code: 'R1-C02-L1', row: 1, column: 2, layer: 1, status: 'Free' },
    ])
    vi.mocked(locationsApi.disableLocationApi).mockResolvedValue({
      id: 10,
      code: 'R1-C02-L1',
      row: 1,
      column: 2,
      layer: 1,
      status: 'Disabled',
    })
    vi.mocked(itemsApi.listItemsApi).mockResolvedValue([
      { id: 1, sku: 'SKU-01', name: '核心部件', specification: 'A1' },
    ])

    const wrapper = mount(InventoryView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('CNT-STAGED-1')
    expect(wrapper.text()).toContain('清障暂存')
    expect(wrapper.text()).toContain('缓冲位 #2')

    await wrapper.get('[data-testid="disable-loc-10"]').trigger('click')
    await flushPromises()
    expect(locationsApi.disableLocationApi).toHaveBeenCalledWith(10)
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/InventoryView.spec.ts
```
Expected: FAIL

- [ ] **Step 3: 实现 `InventoryView.vue`**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/InventoryView.vue`：

```vue
<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import { listContainersApi, listInventoryTransactionsApi } from '@/api/inventory'
import { disableLocationApi, enableLocationApi, listLocationsApi } from '@/api/locations'
import { createItemApi, listItemsApi, updateItemApi } from '@/api/items'
import { useAuth } from '@/composables/useAuth'
import type {
  ContainerStatus,
  ContainerViewDto,
  InventoryTransactionType,
  InventoryTransactionViewDto,
  ItemDto,
  LocationDto,
  LocationStatus,
} from '@/types/wms'
import {
  CONTAINER_STATUS_META,
  INVENTORY_TX_META,
  LOCATION_STATUS_META,
  formatDateTime,
} from '@/utils/formatters'

const { isOperatorOrAbove } = useAuth()

const activeTab = ref<'containers' | 'transactions' | 'locations' | 'items'>('containers')
const loading = ref(false)

// 容器
const containers = ref<ContainerViewDto[]>([])
const containerFilter = reactive({
  sku: '',
  status: '' as ContainerStatus | '',
})
const txDrawerOpen = ref(false)
const drawerContainer = ref<ContainerViewDto | null>(null)
const drawerTransactions = ref<InventoryTransactionViewDto[]>([])

// 流水
const transactions = ref<InventoryTransactionViewDto[]>([])
const txTake = ref(100)

// 库位
const locations = ref<LocationDto[]>([])
const locationFilter = reactive({
  status: '' as LocationStatus | '',
  layer: null as number | null,
})

// 物料
const items = ref<ItemDto[]>([])
const itemDialogOpen = ref(false)
const editingItemId = ref<number | null>(null)
const itemForm = reactive({
  sku: '',
  name: '',
  specification: '',
})

async function loadContainers(): Promise<void> {
  containers.value = await listContainersApi({
    sku: containerFilter.sku || null,
    status: containerFilter.status || null,
  })
}

async function loadTransactions(): Promise<void> {
  transactions.value = await listInventoryTransactionsApi({ take: txTake.value })
}

async function loadLocations(): Promise<void> {
  locations.value = await listLocationsApi({
    status: locationFilter.status || null,
    layer: locationFilter.layer,
  })
}

async function loadItems(): Promise<void> {
  items.value = await listItemsApi()
}

async function loadAll(): Promise<void> {
  loading.value = true
  try {
    await Promise.all([loadContainers(), loadTransactions(), loadLocations(), loadItems()])
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载库存数据失败')
  } finally {
    loading.value = false
  }
}

async function openContainerTx(container: ContainerViewDto): Promise<void> {
  drawerContainer.value = container
  txDrawerOpen.value = true
  try {
    drawerTransactions.value = await listInventoryTransactionsApi({ containerId: container.id, take: 100 })
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载容器流水失败')
  }
}

async function handleToggleLocation(loc: LocationDto): Promise<void> {
  try {
    if (loc.status === 'Disabled') {
      await enableLocationApi(loc.id)
      ElMessage.success(`库位 ${loc.code} 已启用`)
    } else {
      await disableLocationApi(loc.id)
      ElMessage.success(`库位 ${loc.code} 已禁用`)
    }
    await loadLocations()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '更新库位状态失败')
  }
}

function openCreateItem(): void {
  editingItemId.value = null
  itemForm.sku = ''
  itemForm.name = ''
  itemForm.specification = ''
  itemDialogOpen.value = true
}

function openEditItem(item: ItemDto): void {
  editingItemId.value = item.id
  itemForm.sku = item.sku
  itemForm.name = item.name
  itemForm.specification = item.specification ?? ''
  itemDialogOpen.value = true
}

async function handleSaveItem(): Promise<void> {
  if (!itemForm.name.trim() || (!editingItemId.value && !itemForm.sku.trim())) {
    ElMessage.warning('请填写完整的 SKU 与物料名称')
    return
  }
  try {
    if (editingItemId.value) {
      await updateItemApi(editingItemId.value, {
        name: itemForm.name.trim(),
        specification: itemForm.specification.trim() || null,
      })
      ElMessage.success('物料更新成功')
    } else {
      await createItemApi({
        sku: itemForm.sku.trim(),
        name: itemForm.name.trim(),
        specification: itemForm.specification.trim() || null,
      })
      ElMessage.success('物料创建成功')
    }
    itemDialogOpen.value = false
    await loadItems()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '保存物料失败')
  }
}

function formatTxNode(locCode: string | null, bufferId: number | null): string {
  if (locCode) return locCode
  if (bufferId != null) return `缓冲位 #${bufferId}`
  return '--'
}

onMounted(() => void loadAll())
</script>

<template>
  <div class="page-container">
    <el-tabs v-model="activeTab" type="border-card">
      <el-tab-pane label="在库容器" name="containers">
        <div class="sub-toolbar">
          <div class="filters">
            <el-input v-model="containerFilter.sku" clearable placeholder="按 SKU 精确筛选" style="width: 180px" />
            <el-select v-model="containerFilter.status" clearable placeholder="容器状态" style="width: 130px">
              <el-option v-for="(meta, key) in CONTAINER_STATUS_META" :key="key" :label="meta.label" :value="key" />
            </el-select>
            <el-button type="primary" plain @click="loadContainers">查询</el-button>
          </div>
          <el-button :icon="Refresh" :loading="loading" @click="loadAll">刷新全部</el-button>
        </div>

        <el-table v-loading="loading" :data="containers" border stripe>
          <el-table-column prop="barcode" label="容器条码" width="160" />
          <el-table-column prop="sku" label="SKU" width="130" />
          <el-table-column prop="itemName" label="物料名称" min-width="140" />
          <el-table-column prop="quantity" label="数量" width="80" />
          <el-table-column label="状态" width="110">
            <template #default="{ row }">
              <el-tag size="small" :type="CONTAINER_STATUS_META[row.status as ContainerStatus].type">
                {{ CONTAINER_STATUS_META[row.status as ContainerStatus].label }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column label="所在库位 / 暂存位" min-width="180">
            <template #default="{ row }">
              <span v-if="row.locationCode">{{ row.locationCode }}</span>
              <el-tag v-else-if="row.stagingBufferId != null" size="small" type="warning">
                缓冲位 #{{ row.stagingBufferId }}（原库位 #{{ row.originalLocationId }}）
              </el-tag>
              <span v-else>--</span>
            </template>
          </el-table-column>
          <el-table-column label="清障关联任务" width="115">
            <template #default="{ row }">{{ row.stagedByTaskId ? `#${row.stagedByTaskId}` : '--' }}</template>
          </el-table-column>
          <el-table-column label="操作" width="110" fixed="right">
            <template #default="{ row }">
              <el-button size="small" link type="primary" @click="openContainerTx(row)">流水</el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>

      <el-tab-pane label="库存流水" name="transactions">
        <div class="sub-toolbar">
          <div class="filters">
            <el-select v-model="txTake" style="width: 130px" @change="loadTransactions">
              <el-option label="最近 50 条" :value="50" />
              <el-option label="最近 100 条" :value="100" />
              <el-option label="最近 200 条" :value="200" />
              <el-option label="最近 500 条" :value="500" />
            </el-select>
          </div>
          <el-button :icon="Refresh" @click="loadTransactions">刷新流水</el-button>
        </div>

        <el-table :data="transactions" border stripe>
          <el-table-column label="类型" width="105">
            <template #default="{ row }">
              <el-tag size="small" :type="INVENTORY_TX_META[row.type as InventoryTransactionType].type">
                {{ INVENTORY_TX_META[row.type as InventoryTransactionType].label }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column prop="containerBarcode" label="容器条码" width="150">
            <template #default="{ row }">{{ row.containerBarcode || '--' }}</template>
          </el-table-column>
          <el-table-column label="物料" min-width="150">
            <template #default="{ row }">{{ row.sku }} - {{ row.itemName }}</template>
          </el-table-column>
          <el-table-column prop="quantity" label="数量" width="75" />
          <el-table-column label="位置变更" min-width="185">
            <template #default="{ row }">
              {{ formatTxNode(row.fromLocationCode, row.fromBufferId) }} →
              {{ formatTxNode(row.toLocationCode, row.toBufferId) }}
            </template>
          </el-table-column>
          <el-table-column prop="orderNo" label="关联单号" width="150">
            <template #default="{ row }">{{ row.orderNo || '--' }}</template>
          </el-table-column>
          <el-table-column label="发生时间" width="170">
            <template #default="{ row }">{{ formatDateTime(row.occurredAt) }}</template>
          </el-table-column>
        </el-table>
      </el-tab-pane>

      <el-tab-pane label="库位管理" name="locations">
        <div class="sub-toolbar">
          <div class="filters">
            <el-select v-model="locationFilter.status" clearable placeholder="库位状态" style="width: 130px" @change="loadLocations">
              <el-option v-for="(meta, key) in LOCATION_STATUS_META" :key="key" :label="meta.label" :value="key" />
            </el-select>
            <el-input-number v-model="locationFilter.layer" :min="1" :max="20" placeholder="楼层" controls-position="right" style="width: 120px" @change="loadLocations" />
            <el-button plain @click="locationFilter.layer = null; locationFilter.status = ''; loadLocations()">重置</el-button>
          </div>
          <el-button :icon="Refresh" @click="loadLocations">刷新库位</el-button>
        </div>

        <el-table :data="locations" border stripe>
          <el-table-column prop="code" label="库位编码" width="150" />
          <el-table-column prop="layer" label="层" width="70" />
          <el-table-column prop="row" label="排" width="70" />
          <el-table-column prop="column" label="列" width="70" />
          <el-table-column label="状态" width="120">
            <template #default="{ row }">
              <el-tag size="small" :type="LOCATION_STATUS_META[row.status as LocationStatus].type">
                {{ LOCATION_STATUS_META[row.status as LocationStatus].label }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column label="操作" width="130">
            <template #default="{ row }">
              <el-button
                v-if="isOperatorOrAbove && row.status === 'Free'"
                size="small"
                link
                type="danger"
                :data-testid="`disable-loc-${row.id}`"
                @click="handleToggleLocation(row)"
              >
                禁用
              </el-button>
              <el-button
                v-else-if="isOperatorOrAbove && row.status === 'Disabled'"
                size="small"
                link
                type="success"
                :data-testid="`enable-loc-${row.id}`"
                @click="handleToggleLocation(row)"
              >
                启用
              </el-button>
              <span v-else class="muted">--</span>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>

      <el-tab-pane label="物料主数据" name="items">
        <div class="sub-toolbar">
          <div />
          <div class="filters">
            <el-button v-if="isOperatorOrAbove" type="primary" :icon="Plus" @click="openCreateItem">
              新增物料
            </el-button>
            <el-button :icon="Refresh" @click="loadItems">刷新</el-button>
          </div>
        </div>

        <el-table :data="items" border stripe>
          <el-table-column prop="sku" label="SKU" width="160" />
          <el-table-column prop="name" label="物料名称" min-width="180" />
          <el-table-column prop="specification" label="规格说明" min-width="180">
            <template #default="{ row }">{{ row.specification || '--' }}</template>
          </el-table-column>
          <el-table-column v-if="isOperatorOrAbove" label="操作" width="110">
            <template #default="{ row }">
              <el-button size="small" link type="primary" @click="openEditItem(row)">编辑</el-button>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>
    </el-tabs>

    <el-drawer v-model="txDrawerOpen" :title="drawerContainer ? `容器流水：${drawerContainer.barcode}` : '容器流水'" size="560px">
      <el-table :data="drawerTransactions" border size="small">
        <el-table-column label="类型" width="95">
          <template #default="{ row }">
            <el-tag size="small" :type="INVENTORY_TX_META[row.type as InventoryTransactionType].type">
              {{ INVENTORY_TX_META[row.type as InventoryTransactionType].label }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="变更">
          <template #default="{ row }">
            {{ formatTxNode(row.fromLocationCode, row.fromBufferId) }} →
            {{ formatTxNode(row.toLocationCode, row.toBufferId) }}
          </template>
        </el-table-column>
        <el-table-column label="时间" width="160">
          <template #default="{ row }">{{ formatDateTime(row.occurredAt) }}</template>
        </el-table-column>
      </el-table>
    </el-drawer>

    <el-dialog v-model="itemDialogOpen" :title="editingItemId ? '编辑物料' : '新增物料'" width="440px" destroy-on-close>
      <el-form label-width="85px">
        <el-form-item label="SKU">
          <el-input v-model="itemForm.sku" :disabled="Boolean(editingItemId)" placeholder="唯一编码，如 SKU-001" />
        </el-form-item>
        <el-form-item label="名称">
          <el-input v-model="itemForm.name" placeholder="物料名称" />
        </el-form-item>
        <el-form-item label="规格">
          <el-input v-model="itemForm.specification" placeholder="可选规格描述" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="itemDialogOpen = false">取消</el-button>
        <el-button type="primary" @click="handleSaveItem">保存</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; }
.sub-toolbar { display: flex; justify-content: space-between; align-items: center; margin-bottom: 12px; gap: 10px; flex-wrap: wrap; }
.filters { display: flex; gap: 10px; align-items: center; flex-wrap: wrap; }
.muted { color: var(--wcs-text-muted); }
</style>
```

- [ ] **Step 4: 运行测试与类型检查确认通过**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/InventoryView.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }
```
Expected: PASS

- [ ] **Step 5: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/views/InventoryView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/InventoryView.spec.ts
git commit -m "feat(web): 实现库存容器、库存流水、库位启禁用与物料维护页面"
```

---

### Task 10: 仪表盘与 ECharts 图表组件（`EChartPanel` + `DashboardView`）

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/common/EChartPanel.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/DashboardView.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/DashboardView.spec.ts`

**Interfaces:**
- Consumes: `echarts`、`src/api/locations.ts`、`src/api/orders.ts`、`src/api/tasks.ts`、`src/api/inventory.ts`、`src/stores/devices.ts`、`src/composables/useRealtime.ts`、`src/utils/formatters.ts`
- Produces:
  - `EChartPanel.vue`: Props `{ option: EChartsCoreOption; height?: string }`（内置 `ResizeObserver` 与 jsdom 无 2D Canvas 降级保护）
  - `DashboardView.vue`（挂载于 `/dashboard`）

- [ ] **Step 1: 编写 `DashboardView.spec.ts` 失败测试**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/DashboardView.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus from 'element-plus'
import DashboardView from '@/views/DashboardView.vue'
import * as locationsApi from '@/api/locations'
import * as ordersApi from '@/api/orders'
import * as tasksApi from '@/api/tasks'
import * as devicesApi from '@/api/devices'
import * as settingsApi from '@/api/settings'

vi.mock('@/api/locations', () => ({ listLocationsApi: vi.fn() }))
vi.mock('@/api/orders', () => ({
  listInboundOrdersApi: vi.fn(),
  listOutboundOrdersApi: vi.fn(),
  listMoveOrdersApi: vi.fn(),
}))
vi.mock('@/api/tasks', () => ({ listTasksApi: vi.fn() }))
vi.mock('@/api/devices', () => ({
  listDevicesApi: vi.fn(),
  listReservationsApi: vi.fn(),
}))
vi.mock('@/api/settings', () => ({ listChargingPoliciesApi: vi.fn() }))
vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: { value: 'connected' },
    connect: vi.fn().mockResolvedValue(undefined),
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: vi.fn(() => vi.fn()),
  }),
}))

describe('DashboardView 仪表盘', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
  })

  it('聚合展示库位占用率、今日出入库、任务统计与设备状态 KPI', async () => {
    const todayIso = new Date().toISOString()
    vi.mocked(locationsApi.listLocationsApi).mockResolvedValue([
      { id: 1, code: 'R1-C01-L1', row: 1, column: 1, layer: 1, status: 'Occupied' },
      { id: 2, code: 'R1-C02-L1', row: 1, column: 2, layer: 1, status: 'Free' },
      { id: 3, code: 'R1-C01-L2', row: 1, column: 1, layer: 2, status: 'Occupied' },
      { id: 4, code: 'R1-C02-L2', row: 1, column: 2, layer: 2, status: 'Free' },
    ])
    vi.mocked(ordersApi.listInboundOrdersApi).mockResolvedValue([
      { id: 1, orderNo: 'IN-1', status: 'Completed', createdAt: todayIso, lines: [] },
    ])
    vi.mocked(ordersApi.listOutboundOrdersApi).mockResolvedValue([
      { id: 2, orderNo: 'OUT-1', status: 'Picking', createdAt: todayIso, lines: [] },
    ])
    vi.mocked(ordersApi.listMoveOrdersApi).mockResolvedValue([])
    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([
      {
        id: 1,
        taskNo: 'TSK-1',
        type: 'Inbound',
        priority: 10,
        status: 'Completed',
        sourceCode: 'CONVEYOR-01',
        targetCode: 'R1-C01-L1',
        orderNo: 'IN-1',
        parentTaskId: null,
        rerouteCount: 0,
        waitingForClearance: false,
        errorCode: null,
        createdAt: todayIso,
        startedAt: todayIso,
        finishedAt: todayIso,
      },
    ])
    vi.mocked(devicesApi.listDevicesApi).mockResolvedValue([
      {
        deviceId: 'SHUTTLE-01',
        kind: 'Shuttle',
        port: 5101,
        isConnected: true,
        state: 'Idle',
        batteryLevel: 85,
        chargingState: 'NotCharging',
        row: 1,
        column: 1,
        layer: 1,
        isLoaded: false,
        inHoist: false,
        hoistId: null,
        updatedAt: todayIso,
      },
    ])
    vi.mocked(settingsApi.listChargingPoliciesApi).mockResolvedValue([])

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/dashboard', component: DashboardView },
        { path: '/warehouse/modeler', component: { template: '<div />' } },
        { path: '/warehouse/monitor', component: { template: '<div />' } },
        { path: '/operations/tasks', component: { template: '<div />' } },
      ],
    })
    await router.push('/dashboard')
    await router.isReady()

    const wrapper = mount(DashboardView, {
      global: { plugins: [ElementPlus, router] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('50.0%')
    expect(wrapper.text()).toContain('库位占用率')
    expect(wrapper.text()).toContain('今日出入库')
    expect(wrapper.text()).toContain('TSK-1')
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/DashboardView.spec.ts
```
Expected: FAIL

- [ ] **Step 3: 实现 `EChartPanel.vue` 与 `DashboardView.vue`**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/components/common/EChartPanel.vue`：

```vue
<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import * as echarts from 'echarts'
import type { ECharts, EChartsCoreOption } from 'echarts'

const props = withDefaults(
  defineProps<{
    option: EChartsCoreOption
    height?: string
  }>(),
  {
    height: '260px',
  },
)

const containerRef = ref<HTMLDivElement | null>(null)
let chart: ECharts | null = null
let resizeObserver: ResizeObserver | null = null

function supportsCanvas2d(): boolean {
  try {
    const canvas = document.createElement('canvas')
    return Boolean(canvas.getContext && canvas.getContext('2d'))
  } catch {
    return false
  }
}

function renderChart(): void {
  if (!chart) return
  chart.setOption(props.option, { notMerge: true })
}

onMounted(() => {
  const el = containerRef.value
  if (!el || !supportsCanvas2d()) return
  chart = echarts.init(el)
  renderChart()

  if (typeof ResizeObserver !== 'undefined') {
    resizeObserver = new ResizeObserver(() => {
      chart?.resize()
    })
    resizeObserver.observe(el)
  }
})

watch(
  () => props.option,
  () => renderChart(),
  { deep: true },
)

onBeforeUnmount(() => {
  resizeObserver?.disconnect()
  chart?.dispose()
  chart = null
})
</script>

<template>
  <div ref="containerRef" class="echart-box" :style="{ height }" />
</template>

<style scoped>
.echart-box {
  width: 100%;
}
</style>
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/DashboardView.vue`：

```vue
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { Refresh } from '@element-plus/icons-vue'
import type { EChartsCoreOption } from 'echarts'
import { listLocationsApi } from '@/api/locations'
import { listInboundOrdersApi, listMoveOrdersApi, listOutboundOrdersApi } from '@/api/orders'
import { listTasksApi } from '@/api/tasks'
import { useDeviceStore } from '@/stores/devices'
import { useRealtime } from '@/composables/useRealtime'
import EChartPanel from '@/components/common/EChartPanel.vue'
import type { InboundOrderDto, LocationDto, MoveOrderDto, OutboundOrderDto } from '@/types/wms'
import type { TransferTaskDto } from '@/types/wcs'
import { TASK_STATUS_META, TASK_TYPE_META, formatDateTime } from '@/utils/formatters'
import type { TransferTaskStatus, TransferTaskType } from '@/types/realtime'

const router = useRouter()
const deviceStore = useDeviceStore()
const realtime = useRealtime()

const loading = ref(false)
const locations = ref<LocationDto[]>([])
const inboundOrders = ref<InboundOrderDto[]>([])
const outboundOrders = ref<OutboundOrderDto[]>([])
const moveOrders = ref<MoveOrderDto[]>([])
const tasks = ref<TransferTaskDto[]>([])
let unsubs: Array<() => void> = []

function isToday(iso: string): boolean {
  const d = new Date(iso)
  const now = new Date()
  return (
    d.getFullYear() === now.getFullYear() &&
    d.getMonth() === now.getMonth() &&
    d.getDate() === now.getDate()
  )
}

const occupancyStats = computed(() => {
  const total = locations.value.length
  const occupied = locations.value.filter((l) => l.status === 'Occupied').length
  const locked = locations.value.filter((l) => l.status === 'Locked').length
  const reserved = locations.value.filter((l) => l.status === 'Reserved').length
  const free = locations.value.filter((l) => l.status === 'Free').length
  const disabled = locations.value.filter((l) => l.status === 'Disabled').length
  const rate = total > 0 ? ((occupied / total) * 100).toFixed(1) : '0.0'
  return { total, occupied, locked, reserved, free, disabled, rate }
})

const todayOrdersStats = computed(() => ({
  inbound: inboundOrders.value.filter((o) => isToday(o.createdAt)).length,
  outbound: outboundOrders.value.filter((o) => isToday(o.createdAt)).length,
  move: moveOrders.value.filter((o) => isToday(o.createdAt)).length,
}))

const taskStats = computed(() => ({
  total: tasks.value.length,
  queued: tasks.value.filter((t) => t.status === 'Queued').length,
  executing: tasks.value.filter((t) => t.status === 'Executing').length,
  completed: tasks.value.filter((t) => t.status === 'Completed').length,
  failed: tasks.value.filter((t) => t.status === 'Failed').length,
}))

const locationPieOption = computed<EChartsCoreOption>(() => ({
  tooltip: { trigger: 'item' },
  legend: { bottom: 0 },
  series: [
    {
      name: '库位状态',
      type: 'pie',
      radius: ['45%', '72%'],
      data: [
        { name: '空闲', value: occupancyStats.value.free, itemStyle: { color: '#22c55e' } },
        { name: '占用', value: occupancyStats.value.occupied, itemStyle: { color: '#2563eb' } },
        { name: '入库锁定', value: occupancyStats.value.locked, itemStyle: { color: '#f59e0b' } },
        { name: '出库预留', value: occupancyStats.value.reserved, itemStyle: { color: '#8b5cf6' } },
        { name: '禁用', value: occupancyStats.value.disabled, itemStyle: { color: '#94a3b8' } },
      ],
    },
  ],
}))

const taskTypeBarOption = computed<EChartsCoreOption>(() => {
  const types: TransferTaskType[] = [
    'Inbound',
    'Outbound',
    'Move',
    'Clearance',
    'Restore',
    'Charge',
    'LeaveCharger',
  ]
  return {
    tooltip: { trigger: 'axis' },
    grid: { left: 40, right: 20, top: 20, bottom: 32 },
    xAxis: {
      type: 'category',
      data: types.map((t) => TASK_TYPE_META[t].label),
    },
    yAxis: { type: 'value', minInterval: 1 },
    series: [
      {
        name: '任务数',
        type: 'bar',
        barMaxWidth: 32,
        itemStyle: { color: '#3b82f6', borderRadius: [4, 4, 0, 0] },
        data: types.map((t) => tasks.value.filter((x) => x.type === t).length),
      },
    ],
  }
})

const layerOccupancyOption = computed<EChartsCoreOption>(() => {
  const layers = Array.from(new Set(locations.value.map((l) => l.layer))).sort((a, b) => a - b)
  const rates = layers.map((layer) => {
    const inLayer = locations.value.filter((l) => l.layer === layer)
    const occ = inLayer.filter((l) => l.status === 'Occupied').length
    return inLayer.length > 0 ? Number(((occ / inLayer.length) * 100).toFixed(1)) : 0
  })
  return {
    tooltip: { trigger: 'axis', valueFormatter: (v: unknown) => `${v}%` },
    grid: { left: 56, right: 24, top: 18, bottom: 26 },
    xAxis: { type: 'value', max: 100, axisLabel: { formatter: '{value}%' } },
    yAxis: { type: 'category', data: layers.map((l) => `第 ${l} 层`) },
    series: [
      {
        name: '占用率',
        type: 'bar',
        barMaxWidth: 20,
        itemStyle: { color: '#10b981', borderRadius: [0, 4, 4, 0] },
        data: rates,
      },
    ],
  }
})

const recentTasks = computed(() => tasks.value.slice(0, 8))

async function loadDashboard(): Promise<void> {
  loading.value = true
  try {
    const [locList, inList, outList, moveList, taskList] = await Promise.all([
      listLocationsApi(),
      listInboundOrdersApi(),
      listOutboundOrdersApi(),
      listMoveOrdersApi(),
      listTasksApi({ take: 200 }),
      deviceStore.loadDevices(),
      deviceStore.loadLowBatteryThreshold(),
    ])
    locations.value = locList
    inboundOrders.value = inList
    outboundOrders.value = outList
    moveOrders.value = moveList
    tasks.value = taskList
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载仪表盘统计失败')
  } finally {
    loading.value = false
  }
}

onMounted(async () => {
  await loadDashboard()
  await deviceStore.startRealtime()
  unsubs = [
    realtime.on('TaskCompleted', () => void loadDashboard()),
    realtime.on('TaskFailed', () => void loadDashboard()),
    realtime.on('LayoutPublished', () => void loadDashboard()),
  ]
})

onBeforeUnmount(() => {
  for (const off of unsubs) off()
  unsubs = []
  deviceStore.stopRealtime()
})
</script>

<template>
  <div class="dashboard-page">
    <div class="top-bar">
      <div class="quick-links">
        <el-button type="primary" size="small" @click="router.push('/warehouse/monitor')">
          打开实时监控大屏
        </el-button>
        <el-button size="small" @click="router.push('/warehouse/modeler')">仓库建模器</el-button>
        <el-button size="small" @click="router.push('/operations/tasks')">任务中心</el-button>
      </div>
      <el-button size="small" :icon="Refresh" :loading="loading" @click="loadDashboard">刷新</el-button>
    </div>

    <el-row :gutter="14">
      <el-col :xs="24" :sm="12" :lg="6">
        <el-card shadow="never" class="kpi-card">
          <div class="kpi-label">库位占用率</div>
          <div class="kpi-value">{{ occupancyStats.rate }}%</div>
          <div class="kpi-sub">
            占用 {{ occupancyStats.occupied }} / 总计 {{ occupancyStats.total }}（空闲 {{ occupancyStats.free }}）
          </div>
        </el-card>
      </el-col>
      <el-col :xs="24" :sm="12" :lg="6">
        <el-card shadow="never" class="kpi-card">
          <div class="kpi-label">今日出入库</div>
          <div class="kpi-value">{{ todayOrdersStats.inbound + todayOrdersStats.outbound }}</div>
          <div class="kpi-sub">
            入库 {{ todayOrdersStats.inbound }} · 出库 {{ todayOrdersStats.outbound }} · 移库 {{ todayOrdersStats.move }}
          </div>
        </el-card>
      </el-col>
      <el-col :xs="24" :sm="12" :lg="6">
        <el-card shadow="never" class="kpi-card">
          <div class="kpi-label">搬运任务统计</div>
          <div class="kpi-value">{{ taskStats.executing + taskStats.queued }}</div>
          <div class="kpi-sub">
            执行 {{ taskStats.executing }} · 排队 {{ taskStats.queued }} · 完成 {{ taskStats.completed }} · 失败 {{ taskStats.failed }}
          </div>
        </el-card>
      </el-col>
      <el-col :xs="24" :sm="12" :lg="6">
        <el-card shadow="never" class="kpi-card">
          <div class="kpi-label">设备在线状态</div>
          <div class="kpi-value">{{ deviceStore.onlineCount }} / {{ deviceStore.devices.length }}</div>
          <div class="kpi-sub">
            故障 {{ deviceStore.faultCount }} · 低电量 {{ deviceStore.lowBatteryDevices.length }}
          </div>
        </el-card>
      </el-col>
    </el-row>

    <el-row :gutter="14">
      <el-col :xs="24" :lg="8">
        <el-card shadow="never" header="库位状态分布">
          <EChartPanel :option="locationPieOption" height="250px" />
        </el-card>
      </el-col>
      <el-col :xs="24" :lg="10">
        <el-card shadow="never" header="搬运任务类型分布">
          <EChartPanel :option="taskTypeBarOption" height="250px" />
        </el-card>
      </el-col>
      <el-col :xs="24" :lg="6">
        <el-card shadow="never" header="各楼层库位占用率">
          <EChartPanel :option="layerOccupancyOption" height="250px" />
        </el-card>
      </el-col>
    </el-row>

    <el-card shadow="never" header="最近搬运任务">
      <el-table :data="recentTasks" size="small" border>
        <el-table-column prop="taskNo" label="任务号" width="150" />
        <el-table-column label="类型" width="105">
          <template #default="{ row }">
            <el-tag size="small" :type="TASK_TYPE_META[row.type as TransferTaskType].type">
              {{ TASK_TYPE_META[row.type as TransferTaskType].label }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="状态" width="105">
          <template #default="{ row }">
            <el-tag size="small" :type="TASK_STATUS_META[row.status as TransferTaskStatus].type">
              {{ TASK_STATUS_META[row.status as TransferTaskStatus].label }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="路径">
          <template #default="{ row }">{{ row.sourceCode }} → {{ row.targetCode }}</template>
        </el-table-column>
        <el-table-column label="创建时间" width="165">
          <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
        </el-table-column>
      </el-table>
    </el-card>
  </div>
</template>

<style scoped>
.dashboard-page {
  padding: 16px;
  display: flex;
  flex-direction: column;
  gap: 14px;
}
.top-bar {
  display: flex;
  justify-content: space-between;
  align-items: center;
}
.quick-links {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
}
.kpi-card {
  height: 112px;
}
.kpi-label {
  font-size: 13px;
  color: var(--wcs-text-muted);
}
.kpi-value {
  font-size: 26px;
  font-weight: 700;
  margin: 6px 0 4px;
}
.kpi-sub {
  font-size: 12px;
  color: var(--wcs-text-muted);
}
</style>
```

- [ ] **Step 4: 运行测试与类型检查确认通过**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/DashboardView.spec.ts; if ($LASTEXITCODE -eq 0) { npm run typecheck }
```
Expected: PASS

- [ ] **Step 5: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/components/common/EChartPanel.vue WcsDemoSolution/src/WcsDemo.Web/src/views/DashboardView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/DashboardView.spec.ts
git commit -m "feat(web): 实现仪表盘与 ECharts 统计图表组件"
```

---

### Task 11: 系统管理页（用户/角色/操作日志）、全量路由收口与全栈门禁验收

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/UsersView.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/RolesView.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/OperationLogsView.vue`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/router/guards.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/router/index.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/layout/AppShell.vue`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/ForbiddenView.vue`
- Delete: `WcsDemoSolution/src/WcsDemo.Web/src/views/PlaceholderView.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/SystemViews.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/router/__tests__/guards.spec.ts`（同步默认首页 `/dashboard`）
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LoginView.spec.ts`（同步默认首页 `/dashboard`）
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/layout/__tests__/AppShell.spec.ts`（断言侧栏不再显示 `P7` 占位徽标）

**Interfaces:**
- Consumes: `src/api/system.ts`、`src/stores/auth.ts`、`src/utils/formatters.ts`、Task 5–10 全部视图组件
- Produces:
  - `UsersView.vue`（`/system/users`，仅 Admin）
  - `RolesView.vue`（`/system/roles`，仅 Admin）
  - `OperationLogsView.vue`（`/system/logs`，仅 Admin）
  - `DEFAULT_HOME_PATH = '/dashboard'`，12 个真实业务路由全量贯通，零占位页

- [ ] **Step 1: 编写 `SystemViews.spec.ts` 失败测试**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/SystemViews.spec.ts`：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import UsersView from '@/views/UsersView.vue'
import RolesView from '@/views/RolesView.vue'
import OperationLogsView from '@/views/OperationLogsView.vue'
import { useAuthStore } from '@/stores/auth'
import * as systemApi from '@/api/system'

vi.mock('@/api/system', () => ({
  listUsersApi: vi.fn(),
  createUserApi: vi.fn(),
  updateUserApi: vi.fn(),
  updateUserRolesApi: vi.fn(),
  resetUserPasswordApi: vi.fn(),
  listRolesApi: vi.fn(),
  listOperationLogsApi: vi.fn(),
}))

describe('系统管理页面（用户 / 角色 / 操作日志）', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()

    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: 'u-admin', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    vi.mocked(systemApi.listUsersApi).mockResolvedValue([
      {
        id: 'u-admin',
        userName: 'admin',
        displayName: '系统管理员',
        isActive: true,
        createdAt: '2026-11-23T08:00:00Z',
        roles: ['Admin'],
      },
      {
        id: 'u-op',
        userName: 'op1',
        displayName: '一号操作员',
        isActive: true,
        createdAt: '2026-11-30T09:00:00Z',
        roles: ['Operator'],
      },
    ])
    vi.mocked(systemApi.listRolesApi).mockResolvedValue([
      { id: 'r-1', name: 'Admin' },
      { id: 'r-2', name: 'Operator' },
      { id: 'r-3', name: 'Viewer' },
    ])
    vi.mocked(systemApi.listOperationLogsApi).mockResolvedValue([
      {
        id: 1,
        category: 'Layout',
        message: '发布布局版本 v1',
        userName: 'admin',
        occurredAt: '2026-11-30T10:00:00Z',
      },
      {
        id: 2,
        category: 'DeviceControl',
        message: '向设备 SHUTTLE-01 发送清故障指令',
        userName: 'op1',
        occurredAt: '2026-11-30T10:05:00Z',
      },
    ])
  })

  it('UsersView 加载用户列表并展示角色与状态', async () => {
    const wrapper = mount(UsersView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()
    expect(wrapper.text()).toContain('admin')
    expect(wrapper.text()).toContain('一号操作员')
    expect(wrapper.text()).toContain('Operator')
  })

  it('RolesView 展示角色人数统计与 RBAC 权限矩阵', async () => {
    const wrapper = mount(RolesView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()
    expect(wrapper.text()).toContain('Admin')
    expect(wrapper.text()).toContain('Operator')
    expect(wrapper.text()).toContain('Viewer')
    expect(wrapper.text()).toContain('发布 / 回滚仓库布局')
  })

  it('OperationLogsView 展示操作日志并支持关键词过滤', async () => {
    const wrapper = mount(OperationLogsView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()
    expect(wrapper.text()).toContain('发布布局版本 v1')
    expect(wrapper.text()).toContain('DeviceControl')
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npx vitest run src/views/__tests__/SystemViews.spec.ts
```
Expected: FAIL

- [ ] **Step 3: 实现 `UsersView.vue`、`RolesView.vue`、`OperationLogsView.vue`**

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/UsersView.vue`：

```vue
<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { Plus, Refresh } from '@element-plus/icons-vue'
import {
  createUserApi,
  listUsersApi,
  resetUserPasswordApi,
  updateUserApi,
  updateUserRolesApi,
} from '@/api/system'
import { useAuthStore } from '@/stores/auth'
import type { UserRole } from '@/types/auth'
import type { UserSummaryDto } from '@/types/system'
import { formatDateTime } from '@/utils/formatters'

const ALL_ROLES: UserRole[] = ['Admin', 'Operator', 'Viewer']

const authStore = useAuthStore()
const loading = ref(false)
const saving = ref(false)
const users = ref<UserSummaryDto[]>([])

const createOpen = ref(false)
const createForm = reactive({
  userName: '',
  displayName: '',
  password: '',
  email: '',
  roles: ['Operator'] as UserRole[],
})

const editOpen = ref(false)
const editingUser = ref<UserSummaryDto | null>(null)
const editForm = reactive({
  displayName: '',
  isActive: true,
})

const roleOpen = ref(false)
const roleTarget = ref<UserSummaryDto | null>(null)
const selectedRoles = ref<UserRole[]>([])

const passwordOpen = ref(false)
const passwordTarget = ref<UserSummaryDto | null>(null)
const passwordForm = reactive({
  newPassword: '',
  confirmPassword: '',
})

async function loadUsers(): Promise<void> {
  loading.value = true
  try {
    users.value = await listUsersApi()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载用户列表失败')
  } finally {
    loading.value = false
  }
}

function isSelf(user: UserSummaryDto): boolean {
  return authStore.user?.id === user.id || authStore.user?.userName === user.userName
}

function openCreate(): void {
  createForm.userName = ''
  createForm.displayName = ''
  createForm.password = ''
  createForm.email = ''
  createForm.roles = ['Operator']
  createOpen.value = true
}

async function handleCreate(): Promise<void> {
  if (!createForm.userName.trim() || !createForm.displayName.trim() || !createForm.password) {
    ElMessage.warning('请填写用户名、显示名与初始密码')
    return
  }
  if (createForm.roles.length === 0) {
    ElMessage.warning('请至少选择一个角色')
    return
  }
  saving.value = true
  try {
    await createUserApi({
      userName: createForm.userName.trim(),
      displayName: createForm.displayName.trim(),
      password: createForm.password,
      email: createForm.email.trim() || null,
      roles: [...createForm.roles],
    })
    ElMessage.success('用户创建成功')
    createOpen.value = false
    await loadUsers()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '创建用户失败')
  } finally {
    saving.value = false
  }
}

function openEdit(user: UserSummaryDto): void {
  editingUser.value = user
  editForm.displayName = user.displayName
  editForm.isActive = user.isActive
  editOpen.value = true
}

async function handleUpdate(): Promise<void> {
  if (!editingUser.value || !editForm.displayName.trim()) {
    ElMessage.warning('显示名不能为空')
    return
  }
  saving.value = true
  try {
    await updateUserApi(editingUser.value.id, {
      displayName: editForm.displayName.trim(),
      isActive: editForm.isActive,
    })
    ElMessage.success('用户信息已更新')
    editOpen.value = false
    await loadUsers()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '更新用户失败')
  } finally {
    saving.value = false
  }
}

function openRoles(user: UserSummaryDto): void {
  roleTarget.value = user
  selectedRoles.value = [...user.roles]
  roleOpen.value = true
}

async function handleUpdateRoles(): Promise<void> {
  if (!roleTarget.value || selectedRoles.value.length === 0) {
    ElMessage.warning('至少需要保留一个角色')
    return
  }
  if (isSelf(roleTarget.value) && !selectedRoles.value.includes('Admin')) {
    ElMessage.warning('不能移除当前登录管理员自身的 Admin 角色')
    return
  }
  saving.value = true
  try {
    await updateUserRolesApi(roleTarget.value.id, { roles: [...selectedRoles.value] })
    ElMessage.success('用户角色已更新')
    roleOpen.value = false
    await loadUsers()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '更新角色失败')
  } finally {
    saving.value = false
  }
}

function openResetPassword(user: UserSummaryDto): void {
  passwordTarget.value = user
  passwordForm.newPassword = ''
  passwordForm.confirmPassword = ''
  passwordOpen.value = true
}

async function handleResetPassword(): Promise<void> {
  if (!passwordTarget.value || !passwordForm.newPassword) {
    ElMessage.warning('请输入新密码')
    return
  }
  if (passwordForm.newPassword !== passwordForm.confirmPassword) {
    ElMessage.warning('两次输入密码不一致')
    return
  }
  saving.value = true
  try {
    await resetUserPasswordApi(passwordTarget.value.id, { newPassword: passwordForm.newPassword })
    ElMessage.success(`已重置用户 ${passwordTarget.value.userName} 密码`)
    passwordOpen.value = false
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '重置密码失败')
  } finally {
    saving.value = false
  }
}

onMounted(() => void loadUsers())
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <strong>系统账号列表 ({{ users.length }})</strong>
      <div class="actions">
        <el-button type="primary" :icon="Plus" @click="openCreate">新增用户</el-button>
        <el-button :icon="Refresh" :loading="loading" @click="loadUsers">刷新</el-button>
      </div>
    </div>

    <el-table v-loading="loading" :data="users" border stripe>
      <el-table-column prop="userName" label="用户名" width="150" />
      <el-table-column prop="displayName" label="显示名" width="160" />
      <el-table-column label="角色" min-width="180">
        <template #default="{ row }">
          <el-tag
            v-for="r in row.roles"
            :key="r"
            size="small"
            :type="r === 'Admin' ? 'danger' : r === 'Operator' ? 'warning' : 'info'"
            style="margin-right: 6px"
          >
            {{ r }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="状态" width="100">
        <template #default="{ row }">
          <el-tag size="small" :type="row.isActive ? 'success' : 'info'">
            {{ row.isActive ? '启用' : '停用' }}
          </el-tag>
        </template>
      </el-table-column>
      <el-table-column label="创建时间" width="170">
        <template #default="{ row }">{{ formatDateTime(row.createdAt) }}</template>
      </el-table-column>
      <el-table-column label="操作" width="240" fixed="right">
        <template #default="{ row }">
          <el-button size="small" link type="primary" @click="openEdit(row)">编辑</el-button>
          <el-button size="small" link type="warning" @click="openRoles(row)">分配角色</el-button>
          <el-button size="small" link type="danger" @click="openResetPassword(row)">重置密码</el-button>
        </template>
      </el-table-column>
    </el-table>

    <el-dialog v-model="createOpen" title="新增用户" width="460px" destroy-on-close>
      <el-form label-width="85px">
        <el-form-item label="用户名"><el-input v-model="createForm.userName" /></el-form-item>
        <el-form-item label="显示名"><el-input v-model="createForm.displayName" /></el-form-item>
        <el-form-item label="初始密码"><el-input v-model="createForm.password" type="password" show-password /></el-form-item>
        <el-form-item label="邮箱"><el-input v-model="createForm.email" placeholder="可选" /></el-form-item>
        <el-form-item label="分配角色">
          <el-checkbox-group v-model="createForm.roles">
            <el-checkbox v-for="r in ALL_ROLES" :key="r" :value="r">{{ r }}</el-checkbox>
          </el-checkbox-group>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="createOpen = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="handleCreate">创建</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="editOpen" title="编辑用户" width="420px" destroy-on-close>
      <el-form label-width="85px">
        <el-form-item label="显示名"><el-input v-model="editForm.displayName" /></el-form-item>
        <el-form-item label="账号状态">
          <el-switch
            v-model="editForm.isActive"
            active-text="启用"
            inactive-text="停用"
            :disabled="Boolean(editingUser && isSelf(editingUser))"
          />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="editOpen = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="handleUpdate">保存</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="roleOpen" :title="`分配角色：${roleTarget?.userName || ''}`" width="420px" destroy-on-close>
      <el-checkbox-group v-model="selectedRoles">
        <el-checkbox v-for="r in ALL_ROLES" :key="r" :value="r">{{ r }}</el-checkbox>
      </el-checkbox-group>
      <template #footer>
        <el-button @click="roleOpen = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="handleUpdateRoles">保存角色</el-button>
      </template>
    </el-dialog>

    <el-dialog v-model="passwordOpen" :title="`重置密码：${passwordTarget?.userName || ''}`" width="420px" destroy-on-close>
      <el-form label-width="85px">
        <el-form-item label="新密码"><el-input v-model="passwordForm.newPassword" type="password" show-password /></el-form-item>
        <el-form-item label="确认密码"><el-input v-model="passwordForm.confirmPassword" type="password" show-password /></el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="passwordOpen = false">取消</el-button>
        <el-button type="primary" :loading="saving" @click="handleResetPassword">确认重置</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; display: flex; flex-direction: column; gap: 14px; }
.toolbar-card { display: flex; justify-content: space-between; align-items: center; background: var(--wcs-surface); border: 1px solid var(--wcs-border); border-radius: 8px; padding: 12px 14px; }
.actions { display: flex; gap: 10px; }
</style>
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/RolesView.vue`：

```vue
<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { listRolesApi, listUsersApi } from '@/api/system'
import type { RoleDto, UserSummaryDto } from '@/types/system'

const loading = ref(false)
const roles = ref<RoleDto[]>([])
const users = ref<UserSummaryDto[]>([])

const roleDescriptions: Record<string, string> = {
  Admin: '系统最高权限，拥有布局发布/回滚、充电与仿真参数配置、账号与角色管理权限。',
  Operator: '日常仓储作业权限，可执行出入库/移库单据流转、物料库位维护、设备清故障与任务重发。',
  Viewer: '只读观察权限，可浏览仪表盘、监控大屏、布局模型、单据、库存与任务时间线。',
}

const permissionMatrix = [
  { capability: '查看仪表盘、监控大屏、库存、任务与设备状态', admin: true, operator: true, viewer: true },
  { capability: '创建与流转入库单 / 出库单 / 业务移库单', admin: true, operator: true, viewer: false },
  { capability: '维护物料主数据、启禁用空闲库位', admin: true, operator: true, viewer: false },
  { capability: '向设备发送清故障/查状态、失败任务重新下发', admin: true, operator: true, viewer: false },
  { capability: '发布 / 回滚仓库布局版本', admin: true, operator: false, viewer: false },
  { capability: '修改全局/单车充电策略与仿真调度参数', admin: true, operator: false, viewer: false },
  { capability: '用户账号、角色分配与密码重置管理', admin: true, operator: false, viewer: false },
]

const roleCards = computed(() =>
  roles.value.map((r) => ({
    ...r,
    userCount: users.value.filter((u) => u.roles.includes(r.name as never)).length,
    description: roleDescriptions[r.name] ?? '自定义角色',
  })),
)

async function loadAll(): Promise<void> {
  loading.value = true
  try {
    const [roleList, userList] = await Promise.all([listRolesApi(), listUsersApi()])
    roles.value = roleList
    users.value = userList
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载角色信息失败')
  } finally {
    loading.value = false
  }
}

onMounted(() => void loadAll())
</script>

<template>
  <div v-loading="loading" class="page-container">
    <el-row :gutter="14">
      <el-col v-for="role in roleCards" :key="role.id" :xs="24" :md="8">
        <el-card shadow="never" class="role-card">
          <div class="role-head">
            <strong>{{ role.name }}</strong>
            <el-tag size="small" effect="plain">{{ role.userCount }} 名用户</el-tag>
          </div>
          <p class="role-desc">{{ role.description }}</p>
        </el-card>
      </el-col>
    </el-row>

    <el-card shadow="never" header="内置 RBAC 角色权限矩阵">
      <el-table :data="permissionMatrix" border>
        <el-table-column prop="capability" label="功能权限项" min-width="280" />
        <el-table-column label="Admin" width="110" align="center">
          <template #default="{ row }">
            <el-tag size="small" :type="row.admin ? 'success' : 'info'">{{ row.admin ? '允许' : '禁止' }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="Operator" width="110" align="center">
          <template #default="{ row }">
            <el-tag size="small" :type="row.operator ? 'success' : 'info'">{{ row.operator ? '允许' : '禁止' }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="Viewer" width="110" align="center">
          <template #default="{ row }">
            <el-tag size="small" :type="row.viewer ? 'success' : 'info'">{{ row.viewer ? '允许' : '禁止' }}</el-tag>
          </template>
        </el-table-column>
      </el-table>
    </el-card>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; display: flex; flex-direction: column; gap: 14px; }
.role-card { height: 100%; }
.role-head { display: flex; justify-content: space-between; align-items: center; margin-bottom: 8px; }
.role-desc { margin: 0; font-size: 13px; color: var(--wcs-text-muted); line-height: 1.5; }
</style>
```

创建 `WcsDemoSolution/src/WcsDemo.Web/src/views/OperationLogsView.vue`：

```vue
<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { Refresh } from '@element-plus/icons-vue'
import { listOperationLogsApi } from '@/api/system'
import type { OperationLogDto } from '@/types/system'
import { formatDateTime } from '@/utils/formatters'

const loading = ref(false)
const logs = ref<OperationLogDto[]>([])
const take = ref(100)
const categoryFilter = ref('')
const keyword = ref('')

const categories = computed(() =>
  Array.from(new Set(logs.value.map((l) => l.category))).sort(),
)

const filteredLogs = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  return logs.value.filter((log) => {
    if (categoryFilter.value && log.category !== categoryFilter.value) return false
    if (!kw) return true
    return (
      log.message.toLowerCase().includes(kw) ||
      (log.userName ?? '').toLowerCase().includes(kw) ||
      log.category.toLowerCase().includes(kw)
    )
  })
})

async function loadLogs(): Promise<void> {
  loading.value = true
  try {
    logs.value = await listOperationLogsApi(take.value)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载操作日志失败')
  } finally {
    loading.value = false
  }
}

onMounted(() => void loadLogs())
</script>

<template>
  <div class="page-container">
    <div class="toolbar-card">
      <div class="filters">
        <el-select v-model="categoryFilter" clearable placeholder="全部分类" style="width: 150px">
          <el-option v-for="c in categories" :key="c" :label="c" :value="c" />
        </el-select>
        <el-input v-model="keyword" clearable placeholder="搜索操作内容 / 操作人" style="width: 240px" />
        <el-select v-model="take" style="width: 120px" @change="loadLogs">
          <el-option label="最近 100" :value="100" />
          <el-option label="最近 200" :value="200" />
          <el-option label="最近 500" :value="500" />
        </el-select>
      </div>
      <el-button :icon="Refresh" :loading="loading" @click="loadLogs">刷新</el-button>
    </div>

    <el-table v-loading="loading" :data="filteredLogs" border stripe>
      <el-table-column prop="id" label="ID" width="80" />
      <el-table-column prop="category" label="模块分类" width="145">
        <template #default="{ row }">
          <el-tag size="small" effect="plain">{{ row.category }}</el-tag>
        </template>
      </el-table-column>
      <el-table-column prop="message" label="审计详情" min-width="300" />
      <el-table-column prop="userName" label="操作人" width="130">
        <template #default="{ row }">{{ row.userName || 'system' }}</template>
      </el-table-column>
      <el-table-column label="操作时间" width="175">
        <template #default="{ row }">{{ formatDateTime(row.occurredAt) }}</template>
      </el-table-column>
    </el-table>
  </div>
</template>

<style scoped>
.page-container { padding: 16px; display: flex; flex-direction: column; gap: 14px; }
.toolbar-card { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px; background: var(--wcs-surface); border: 1px solid var(--wcs-border); border-radius: 8px; padding: 12px 14px; }
.filters { display: flex; gap: 10px; flex-wrap: wrap; }
</style>
```

- [ ] **Step 4: 全量接入路由、移除 `PlaceholderView` 与 `P7` 占位徽标、切换默认首页为 `/dashboard`**

1. 更新 `WcsDemoSolution/src/WcsDemo.Web/src/router/guards.ts`：
   - `export const DEFAULT_HOME_PATH = '/dashboard'`
   - 移除 `NavItem.implementedInPhase6` 字段（全部 12 项均已实现）。
2. 更新 `WcsDemoSolution/src/WcsDemo.Web/src/components/layout/AppShell.vue`：
   - 移除 `<span v-if="!collapsed && !item.implementedInPhase6" class="nav-badge">P7</span>` 及 `.nav-badge` 样式。
3. 更新 `WcsDemoSolution/src/WcsDemo.Web/src/views/ForbiddenView.vue`：
   - 按钮文案改为「返回仪表盘」（指向 `DEFAULT_HOME_PATH`）。
4. 更新 `WcsDemoSolution/src/WcsDemo.Web/src/router/index.ts`：将全部 11 个原 `PlaceholderView` 路由指向真实组件（使用动态懒加载 `() => import('@/views/...')` 保持首屏轻量）：
   - `dashboard` → `() => import('@/views/DashboardView.vue')`
   - `warehouse/monitor` → `() => import('@/views/LiveMonitorView.vue')`
   - `business/inbound` → `() => import('@/views/InboundOrdersView.vue')`
   - `business/outbound` → `() => import('@/views/OutboundOrdersView.vue')`
   - `business/moves` → `() => import('@/views/MoveOrdersView.vue')`
   - `business/inventory` → `() => import('@/views/InventoryView.vue')`
   - `operations/tasks` → `() => import('@/views/TasksView.vue')`
   - `operations/devices` → `() => import('@/views/DevicesView.vue')`
   - `system/users` → `() => import('@/views/UsersView.vue')`
   - `system/roles` → `() => import('@/views/RolesView.vue')`
   - `system/logs` → `() => import('@/views/OperationLogsView.vue')`
5. 删除 `WcsDemoSolution/src/WcsDemo.Web/src/views/PlaceholderView.vue`。
6. 同步更新既有测试默认首页断言：
   - `src/router/__tests__/guards.spec.ts`：测试 `makeRouter()` 增加 `/dashboard` 路由，并断言已登录访问 `/login` 跳转至 `/dashboard`。
   - `src/views/__tests__/LoginView.spec.ts`：断言协议相对路径回退至 `/dashboard`。
   - `src/components/layout/__tests__/AppShell.spec.ts`：追加 `expect(wrapper.text()).not.toContain('P7')`。

- [ ] **Step 5: 执行全量前端与后端质量门禁验证**

前端全套验证：
```powershell
Set-Location "WcsDemoSolution/src/WcsDemo.Web"; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run test:run }; if ($LASTEXITCODE -eq 0) { npm run build }
```
Expected: `typecheck` / `lint` / `test:run` / `build` 全部 0 错误通过。

后端零回归确认（需 `BypassSandbox: true`）：
```powershell
dotnet test WcsDemoSolution/WcsDemoSolution.slnx
```
Expected: 后端既有 443 个测试全部通过，0 失败。

- [ ] **Step 6: 提交**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/views/UsersView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/RolesView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/OperationLogsView.vue WcsDemoSolution/src/WcsDemo.Web/src/router/guards.ts WcsDemoSolution/src/WcsDemo.Web/src/router/index.ts WcsDemoSolution/src/WcsDemo.Web/src/components/layout/AppShell.vue WcsDemoSolution/src/WcsDemo.Web/src/views/ForbiddenView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/SystemViews.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/router/__tests__/guards.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LoginView.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/components/layout/__tests__/AppShell.spec.ts
git rm WcsDemoSolution/src/WcsDemo.Web/src/views/PlaceholderView.vue
git commit -m "feat(web): 实现系统管理三页并完成全量业务路由收口"
```

---

## 阶段收尾验收清单（合并 `main` 后）

- [ ] 前端 `npm run typecheck`、`npm run lint`、`npm run test:run`、`npm run build` 全部通过（无警告阻塞，0 失败）
- [ ] 后端 `dotnet test WcsDemoSolution/WcsDemoSolution.slnx` 443 用例全绿（零改动、零回归）
- [ ] 全量对照设计文档 8.1–8.4 与 10 演示脚本：仪表盘、建模器、实时监控大屏、入库/出库/移库/库存、任务中心（含清障恢复时间线与失败重发）、设备管理（含载货/轿厢标识与充电/仿真参数弹窗）、用户/角色/操作日志全部贯通
- [ ] 更新 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md` 同步阶段 7 交付摘要与总测试数
