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
  | { type: 'ChargingStation'; layer: number; row?: number; column?: number }
  | { type: 'ConveyorPort'; deviceId: string }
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
  const chargingCoordMatch = /^ChargingStation\((\d+),(\d+),(\d+)\)$/.exec(key)
  if (chargingCoordMatch) {
    return {
      type: 'ChargingStation',
      layer: Number(chargingCoordMatch[1]),
      row: Number(chargingCoordMatch[2]),
      column: Number(chargingCoordMatch[3]),
    }
  }
  const chargingMatch = /^ChargingStation\((\d+)\)$/.exec(key)
  if (chargingMatch) {
    return { type: 'ChargingStation', layer: Number(chargingMatch[1]) }
  }
  const conveyorPortMatch = /^ConveyorPort\(([^)]+)\)$/.exec(key)
  if (conveyorPortMatch) {
    return { type: 'ConveyorPort', deviceId: conveyorPortMatch[1] }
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
  IdleCharge: { label: '闲时补电', type: 'info' },
  LeaveCharger: { label: '充满离桩', type: 'info' },
}

export const TASK_STATUS_META: Record<TransferTaskStatus, StatusMeta> = {
  Queued: { label: '排队中', type: 'info' },
  Executing: { label: '执行中', type: 'primary' },
  WaitingPickup: { label: '待确认搬离', type: 'warning' },
  Completed: { label: '已完成', type: 'success' },
  Failed: { label: '失败', type: 'danger' },
  Cancelled: { label: '已取消', type: 'info' },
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
  WaitingPickup: { label: '等待人工搬离', type: 'warning' },
}

export function getTaskTypeLabel(type: TransferTaskType): string {
  return TASK_TYPE_META[type]?.label ?? type
}

export function getDeviceStateMeta(state: DeviceRunState): StatusMeta {
  return DEVICE_STATE_META[state] ?? { label: state, type: 'info' }
}
