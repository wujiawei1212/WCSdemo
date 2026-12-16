import type { DeviceKind } from './layout'

/** 设备实时运行状态 */
export type DeviceRunState = 'Idle' | 'Busy' | 'Fault' | 'Charging' | 'Offline'

/** 设备充电状态 */
export type DeviceChargingState = 'NotCharging' | 'Charging' | 'FullyCharged'

/** WCS 搬运与调度任务类型 */
export type TransferTaskType =
  | 'Inbound'
  | 'Outbound'
  | 'Move'
  | 'Clearance'
  | 'Restore'
  | 'Charge'
  | 'IdleCharge'
  | 'LeaveCharger'
  | 'LeaveConveyor'
  | 'Yield'

/** WCS 搬运任务生命周期状态 */
export type TransferTaskStatus =
  | 'Queued'
  | 'Executing'
  | 'WaitingPickup'
  | 'Completed'
  | 'Failed'
  | 'Cancelled'

/** 任务分段指令步骤执行状态 */
export type TaskStepStatus = 'Pending' | 'Dispatching' | 'Accepted' | 'Running' | 'Completed' | 'Failed' | 'TimedOut'

/** SignalR `DeviceStatusChanged` 实时事件载荷 */
export interface DeviceStatusChangedEvent {
  deviceId: string
  kind: DeviceKind
  state: DeviceRunState
  batteryLevel: number | null
  chargingState: DeviceChargingState
  row: number | null
  column: number | null
  layer: number | null
  /** 设备当前是否载货（Shuttle 货叉载盘 / Conveyor 站台占货，区别于库存容器在途状态） */
  isLoaded: boolean
  /** 穿梭车当前是否位于提升机轿厢内 */
  inHoist: boolean
  /** 所在提升机设备编号（仅 `inHoist=true` 时有值） */
  hoistId: string | null
  updatedAt: string
}

/** SignalR `TaskProgress` 任务步骤推进事件载荷 */
export interface TaskProgressEvent {
  taskId: number
  taskNo: string
  taskType: TransferTaskType
  taskStatus: TransferTaskStatus
  stepId: number
  deviceId: string
  command: string
  stepStatus: TaskStepStatus
  segmentIndex: number
  occurredAt: string
}

/** SignalR `TaskCompleted` / `TaskFailed` 任务终态事件载荷 */
export interface TaskTerminalEvent {
  taskId: number
  taskNo: string
  taskType: TransferTaskType
  status: TransferTaskStatus
  errorCode: string | null
  occurredAt: string
}

/** SignalR `LayoutPublished` 仓库布局新版本发布通知载荷 */
export interface LayoutPublishedEvent {
  warehouseId: number
  versionNumber: number
  publishedAt: string
}

/** SignalR `TaskWaiting` 资源预约等待事件载荷 */
export interface TaskWaitingEvent {
  taskId: number
  taskNo: string
  deviceId: string
  resourceKey: string
  waitedSeconds: number
  occurredAt: string
}

/** SignalR `TaskRerouted` 等待超时自动改道结果事件载荷 */
export interface TaskReroutedEvent {
  taskId: number
  taskNo: string
  deviceId: string
  rerouteCount: number
  succeeded: boolean
  detail: string
  occurredAt: string
}

/** SignalR `RelocationCreated` 清障/恢复子任务创建事件载荷 */
export interface RelocationCreatedEvent {
  parentTaskId: number
  /** 父任务可读编号（兼容旧版推送未携带该字段时的可选值） */
  parentTaskNo?: string | null
  childTaskId: number
  childTaskNo: string
  taskType: TransferTaskType
  sourceCode: string
  targetCode: string
  occurredAt: string
}

/** SignalR `/hubs/monitor` 强类型事件名与载荷映射表 */
export interface MonitorEventMap {
  DeviceStatusChanged: DeviceStatusChangedEvent
  TaskProgress: TaskProgressEvent
  TaskCompleted: TaskTerminalEvent
  TaskFailed: TaskTerminalEvent
  LayoutPublished: LayoutPublishedEvent
  TaskWaiting: TaskWaitingEvent
  TaskRerouted: TaskReroutedEvent
  RelocationCreated: RelocationCreatedEvent
}
