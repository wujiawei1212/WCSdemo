import type { DeviceKind, GridCellKind, LayoutCellModel, LayoutDeviceModel } from '@/types/layout'
import type { DeviceChargingState, DeviceRunState } from '@/types/realtime'
import type { EditorTool, SelectedCellCoord } from '@/stores/layout'

/** 画布工作模式：modeling 建模编辑器 / monitor 实时监控大屏 */
export type CanvasMode = 'editor' | 'monitor'

/** 画布视口缩放与平移状态 */
export interface CanvasViewport {
  scale: number
  offsetX: number
  offsetY: number
}

/** 阶段 7 监控大屏库位状态叠加信息 */
export interface CanvasLocationOverlay {
  row: number
  column: number
  status: 'Free' | 'Occupied' | 'Locked' | 'Reserved' | 'Disabled'
  containerBarcode?: string
  /** 当前缓冲位上精确 1:1 映射到的清障暂存容器数量（基于 `buffer.id === container.stagingBufferId` 计算） */
  bufferOccupiedCount?: number
}

/** 阶段 7 监控大屏实时设备叠加信息 */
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
  waitingPickup?: boolean
}

/** 阶段 7 监控大屏空间预约格叠加信息 */
export interface CanvasReservationOverlay {
  row: number
  column: number
  deviceId: string
  kind: 'Physical' | 'Window' | 'Exclusive'
}

/** 传递给 `WarehouseKonvaRenderer` 的完整渲染状态快照 */
export interface CanvasRenderState {
  mode: CanvasMode
  rows: number
  columns: number
  layer: number
  cells: LayoutCellModel[]
  devices: LayoutDeviceModel[]
  tool: EditorTool
  selectedCell: SelectedCellCoord | null
  selectedDeviceId: string | null
  invalidCellKeys: Set<string>
  readOnly: boolean
  fillPreviewRect: { r1: number; c1: number; r2: number; c2: number } | null
  locationOverlays?: CanvasLocationOverlay[]
  liveDevices?: CanvasLiveDevice[]
  reservations?: CanvasReservationOverlay[]
  showReservations?: boolean
}

/** 各类网格单元在画布上的配色与短标签元数据 */
export const CELL_KIND_META: Record<
  GridCellKind,
  { label: string; shortLabel: string; fill: string; stroke: string; textColor: string }
> = {
  Location: {
    label: '库位',
    shortLabel: '库位',
    fill: '#eff6ff',
    stroke: '#93c5fd',
    textColor: '#1d4ed8',
  },
  Aisle: {
    label: '过道',
    shortLabel: '过道',
    fill: '#f1f5f9',
    stroke: '#cbd5e1',
    textColor: '#475569',
  },
  ChargingStation: {
    label: '充电桩',
    shortLabel: '⚡桩',
    fill: '#ecfdf5',
    stroke: '#34d399',
    textColor: '#047857',
  },
  Buffer: {
    label: '缓冲位',
    shortLabel: '缓冲',
    fill: '#fffbeb',
    stroke: '#fbbf24',
    textColor: '#b45309',
  },
  HoistAccess: {
    label: '井道口',
    shortLabel: '井道',
    fill: '#f5f3ff',
    stroke: '#a78bfa',
    textColor: '#6d28d9',
  },
  Conveyor: {
    label: '输送线',
    shortLabel: '线',
    fill: '#ccfbf1',
    stroke: '#0f766e',
    textColor: '#115e59',
  },
}
