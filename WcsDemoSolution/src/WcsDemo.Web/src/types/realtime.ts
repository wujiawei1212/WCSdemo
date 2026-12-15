import type { DeviceKind } from './layout'

export type DeviceRunState = 'Idle' | 'Busy' | 'Fault' | 'Charging' | 'Offline'

export type DeviceChargingState = 'NotCharging' | 'Charging' | 'FullyCharged'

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

export type TransferTaskStatus =
  | 'Queued'
  | 'Executing'
  | 'WaitingPickup'
  | 'Completed'
  | 'Failed'
  | 'Cancelled'

export type TaskStepStatus = 'Pending' | 'Dispatching' | 'Accepted' | 'Running' | 'Completed' | 'Failed' | 'TimedOut'

export interface DeviceStatusChangedEvent {
  deviceId: string
  kind: DeviceKind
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

export interface TaskTerminalEvent {
  taskId: number
  taskNo: string
  taskType: TransferTaskType
  status: TransferTaskStatus
  errorCode: string | null
  occurredAt: string
}

export interface LayoutPublishedEvent {
  warehouseId: number
  versionNumber: number
  publishedAt: string
}

export interface TaskWaitingEvent {
  taskId: number
  taskNo: string
  deviceId: string
  resourceKey: string
  waitedSeconds: number
  occurredAt: string
}

export interface TaskReroutedEvent {
  taskId: number
  taskNo: string
  deviceId: string
  rerouteCount: number
  succeeded: boolean
  detail: string
  occurredAt: string
}

export interface RelocationCreatedEvent {
  parentTaskId: number
  parentTaskNo?: string | null
  childTaskId: number
  childTaskNo: string
  taskType: TransferTaskType
  sourceCode: string
  targetCode: string
  occurredAt: string
}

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
