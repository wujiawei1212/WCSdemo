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
  | 'ConveyorPort'

export type ReservationKind = 'Physical' | 'Window' | 'Exclusive'

export type TaskEventType =
  | 'ReservationWait'
  | 'Reroute'
  | 'Clearance'
  | 'Restore'
  | 'Fault'
  | 'WaitingPickup'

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
  parentTaskNo?: string | null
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
  chargeInterruptibleThreshold: number
  idleChargeTriggerThreshold: number
  idleChargeDelayMinutes: number
  targetChargeLevel: number
  allowChargeDuringTask: boolean
  chargeTaskPriority: ChargingPriority
}

export interface UpdateChargingPolicyRequest {
  lowBatteryThreshold: number
  criticalBatteryThreshold: number
  chargeInterruptibleThreshold: number
  idleChargeTriggerThreshold: number
  idleChargeDelayMinutes: number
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
  standbyBatteryDrainPerMinute: number
  chargeRatePerSecond: number
  targetChargeLevel: number
  statusReportIntervalSeconds: number
  randomFailureRate: number
  failOnTaskNumber: number
  waitTimeoutSeconds: number
  rerouteLimit: number
  autoConfirmOutboundPickup: boolean
}

export type UpdateSimulationSettingRequest = Omit<SimulationSettingDto, 'id'>
