import type { DeviceKind } from './layout'
import type {
  DeviceChargingState,
  DeviceRunState,
  TaskStepStatus,
  TransferTaskStatus,
  TransferTaskType,
} from './realtime'

/** 空间预约资源类型 */
export type ReservationResourceType =
  | 'Cell'
  | 'ChargingStation'
  | 'Buffer'
  | 'HoistAccess'
  | 'HoistCabin'
  | 'HoistShaft'
  | 'ConveyorPort'

/** 空间预约模式（Physical 物理占用；Window 路径时间窗；Exclusive 独占互斥） */
export type ReservationKind = 'Physical' | 'Window' | 'Exclusive'

/** 任务调度审计事件类型 */
export type TaskEventType =
  | 'ReservationWait'
  | 'Reroute'
  | 'Clearance'
  | 'Restore'
  | 'Fault'
  | 'WaitingPickup'

/** 自动充电任务调度优先级 */
export type ChargingPriority = 'Low' | 'Normal' | 'High'

/** 设备运行视图 DTO */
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
  /** 设备当前是否载货（设备硬件上报的载货传感器状态，区别于 WMS 货位占用状态） */
  isLoaded: boolean
  /** 穿梭车当前是否处于提升机轿厢内 */
  inHoist: boolean
  hoistId: string | null
  updatedAt: string
}

/** 空间预约记录 DTO */
export interface ReservationViewDto {
  resourceKey: string
  resourceType: ReservationResourceType
  deviceId: string
  taskId: number | null
  kind: ReservationKind
  direction: string
  acquiredAt: string
}

/** WCS 搬运任务 DTO */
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
  /** 可选父任务可读编号（与 `parentTaskId` 配套返回，兼容历史数据缺省场景） */
  parentTaskNo?: string | null
  rerouteCount: number
  waitingForClearance: boolean
  errorCode: string | null
  createdAt: string
  startedAt: string | null
  finishedAt: string | null
}

/** 搬运任务分段指令步骤 DTO */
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

/** 任务调度事件 DTO */
export interface TaskEventDto {
  id: number
  transferTaskId: number
  type: TaskEventType
  detail: string
  occurredAt: string
}

/** 穿梭车充电策略 DTO（`deviceId=null` 表示全局默认策略） */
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

/** 更新充电策略请求载荷 */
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

/** 设备仿真与调度参数配置 DTO */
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

/** 更新仿真参数请求载荷 */
export type UpdateSimulationSettingRequest = Omit<SimulationSettingDto, 'id'>
