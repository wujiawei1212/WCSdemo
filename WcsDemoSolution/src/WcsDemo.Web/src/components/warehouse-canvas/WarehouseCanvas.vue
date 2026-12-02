<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { DeviceKind, GridCellKind, LayoutCellModel, LayoutDeviceModel } from '@/types/layout'
import type { EditorTool, SelectedCellCoord } from '@/stores/layout'
import { GRID_DIR } from '@/utils/connectivityCodec'
import {
  PAN_DRAG_THRESHOLD_PX,
  computeFitViewport,
  pixelToCell,
  pixelToEdge,
  screenToWorld,
  zoomViewportAroundPoint,
} from './geometry'
import { WarehouseKonvaRenderer } from './renderer'
import {
  CELL_KIND_META,
  type CanvasLiveDevice,
  type CanvasLocationOverlay,
  type CanvasMode,
  type CanvasReservationOverlay,
  type CanvasViewport,
} from './types'

const props = withDefaults(
  defineProps<{
    mode: CanvasMode
    rows: number
    columns: number
    layer: number
    cells: LayoutCellModel[]
    devices: LayoutDeviceModel[]
    tool?: EditorTool
    selectedCell?: SelectedCellCoord | null
    selectedDeviceId?: string | null
    invalidCellKeys?: Set<string>
    readOnly?: boolean
    locationOverlays?: CanvasLocationOverlay[]
    liveDevices?: CanvasLiveDevice[]
    reservations?: CanvasReservationOverlay[]
    showReservations?: boolean
  }>(),
  {
    tool: 'select',
    selectedCell: null,
    selectedDeviceId: null,
    invalidCellKeys: () => new Set<string>(),
    readOnly: false,
    locationOverlays: undefined,
    liveDevices: undefined,
    reservations: undefined,
    showReservations: false,
  },
)

const emit = defineEmits<{
  (e: 'select-cell', coord: SelectedCellCoord | null): void
  (e: 'select-device', deviceId: string | null): void
  (e: 'paint-cell', payload: { row: number; column: number; kind: GridCellKind }): void
  (e: 'erase-cell', payload: { row: number; column: number }): void
  (e: 'batch-fill', payload: { r1: number; c1: number; r2: number; c2: number }): void
  (e: 'toggle-edge', payload: { row: number; column: number; direction: number }): void
  (e: 'move-device', payload: { deviceId: string; row: number; column: number }): void
  (e: 'drop-new-device', payload: { kind: DeviceKind; row: number; column: number }): void
}>()

interface PendingPanState {
  startX: number
  startY: number
  offsetX: number
  offsetY: number
  startedOnDevice: boolean
  startCell: { row: number; column: number } | null
  moved: boolean
}

const containerRef = ref<HTMLDivElement | null>(null)
const viewport = ref<CanvasViewport>({ scale: 1, offsetX: 0, offsetY: 0 })
const fillPreviewRect = ref<{ r1: number; c1: number; r2: number; c2: number } | null>(null)
const isPanning = ref(false)
const isSpacePressed = ref(false)

let renderer: WarehouseKonvaRenderer | null = null
let resizeObserver: ResizeObserver | null = null
let isPointerDown = false
let directPanStart: { x: number; y: number; offsetX: number; offsetY: number } | null = null
let pendingPan: PendingPanState | null = null
let lastHandledPanMoveEvent: MouseEvent | null = null
let suppressNextDeviceClick = false
let suppressClickTimer: number | null = null
let windowPanListening = false
let lastPaintedKey = ''
let connectAnchor: { row: number; column: number } | null = null

const zoomPercent = computed(() => `${Math.round(viewport.value.scale * 100)}%`)

const isPanReady = computed(() => {
  if (isSpacePressed.value) return true
  if (props.mode === 'monitor' || props.readOnly) return true
  return props.tool === 'pan' || props.tool === 'select'
})

const legendItems = Object.entries(CELL_KIND_META).map(([key, meta]) => ({
  key,
  ...meta,
}))

function isEditableTarget(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) return false
  const tagName = target.tagName
  if (tagName === 'INPUT' || tagName === 'TEXTAREA' || tagName === 'SELECT') {
    return true
  }
  return target.isContentEditable
}

function paintToolKind(tool: EditorTool): GridCellKind | null {
  switch (tool) {
    case 'paint-location':
      return 'Location'
    case 'paint-aisle':
      return 'Aisle'
    case 'paint-charging':
      return 'ChargingStation'
    case 'paint-buffer':
      return 'Buffer'
    case 'paint-hoist':
      return 'HoistAccess'
    case 'paint-conveyor':
      return 'Conveyor'
    default:
      return null
  }
}

/** 仅同步视口缩放与偏移（O(1) 平滑渲染，不触发全量图元重建） */
function syncViewport(): void {
  renderer?.setViewport(viewport.value)
}

function redraw(): void {
  if (!renderer) return
  renderer.setViewport(viewport.value)
  renderer.render({
    mode: props.mode,
    rows: props.rows,
    columns: props.columns,
    layer: props.layer,
    cells: props.cells,
    devices: props.devices,
    tool: props.tool,
    selectedCell: props.selectedCell,
    selectedDeviceId: props.selectedDeviceId,
    invalidCellKeys: props.invalidCellKeys,
    readOnly: props.readOnly,
    fillPreviewRect: fillPreviewRect.value,
    locationOverlays: props.locationOverlays,
    liveDevices: props.liveDevices,
    reservations: props.reservations,
    showReservations: props.showReservations,
  })
}

function fitToContainer(): void {
  const el = containerRef.value
  if (!el) return
  const rect = el.getBoundingClientRect()
  viewport.value = computeFitViewport(rect.width || 800, rect.height || 540, props.rows, props.columns)
  syncViewport()
}

function zoomBy(delta: number, anchor?: { x: number; y: number }): void {
  const el = containerRef.value
  const rect = el?.getBoundingClientRect()
  const width = rect?.width || 800
  const height = rect?.height || 540
  const anchorX = anchor ? anchor.x : width / 2
  const anchorY = anchor ? anchor.y : height / 2
  viewport.value = zoomViewportAroundPoint(
    viewport.value,
    viewport.value.scale + delta,
    anchorX,
    anchorY,
  )
  syncViewport()
}

function handleWheel(evt: WheelEvent): void {
  evt.preventDefault()
  const el = containerRef.value
  if (!el) {
    zoomBy(evt.deltaY < 0 ? 0.1 : -0.1)
    return
  }
  const rect = el.getBoundingClientRect()
  zoomBy(evt.deltaY < 0 ? 0.1 : -0.1, {
    x: evt.clientX - rect.left,
    y: evt.clientY - rect.top,
  })
}

function worldPointFromEvent(evt: MouseEvent | DragEvent): { x: number; y: number } | null {
  const el = containerRef.value
  if (!el) return null
  return screenToWorld(evt.clientX, evt.clientY, el.getBoundingClientRect(), viewport.value)
}

function clearSuppressClickTimer(): void {
  if (suppressClickTimer !== null) {
    window.clearTimeout(suppressClickTimer)
    suppressClickTimer = null
  }
}

function scheduleClearSuppressClick(): void {
  clearSuppressClickTimer()
  suppressClickTimer = window.setTimeout(() => {
    suppressNextDeviceClick = false
    suppressClickTimer = null
  }, 0)
}

function handleWindowMouseMove(evt: MouseEvent): void {
  handlePanMove(evt)
}

function handleWindowMouseUp(): void {
  handlePanEnd()
}

function attachWindowPanListeners(): void {
  if (windowPanListening) return
  window.addEventListener('mousemove', handleWindowMouseMove)
  // 使用捕获阶段监听 mouseup，确保任何子节点的事件处理都不会吞掉平移结束信号
  window.addEventListener('mouseup', handleWindowMouseUp, true)
  windowPanListening = true
}

function detachWindowPanListeners(): void {
  if (!windowPanListening) return
  window.removeEventListener('mousemove', handleWindowMouseMove)
  window.removeEventListener('mouseup', handleWindowMouseUp, true)
  windowPanListening = false
}

function cancelPanState(): void {
  directPanStart = null
  pendingPan = null
  lastHandledPanMoveEvent = null
  isPanning.value = false
  detachWindowPanListeners()
}

function startDirectPan(evt: MouseEvent): void {
  evt.preventDefault()
  clearSuppressClickTimer()
  suppressNextDeviceClick = true
  pendingPan = null
  directPanStart = {
    x: evt.clientX,
    y: evt.clientY,
    offsetX: viewport.value.offsetX,
    offsetY: viewport.value.offsetY,
  }
  isPanning.value = true
  attachWindowPanListeners()
}

function handlePanMove(evt: MouseEvent): void {
  if (evt === lastHandledPanMoveEvent) return
  lastHandledPanMoveEvent = evt

  // 真实浏览器事件中若已无任何按键按下（如在窗口外松手丢弃了 mouseup），自动兜底退出平移态
  if (evt.isTrusted && evt.buttons === 0) {
    cancelPanState()
    return
  }

  if (directPanStart) {
    viewport.value = {
      ...viewport.value,
      offsetX: directPanStart.offsetX + (evt.clientX - directPanStart.x),
      offsetY: directPanStart.offsetY + (evt.clientY - directPanStart.y),
    }
    syncViewport()
    return
  }

  if (!pendingPan) return
  const dx = evt.clientX - pendingPan.startX
  const dy = evt.clientY - pendingPan.startY
  if (!pendingPan.moved && Math.hypot(dx, dy) > PAN_DRAG_THRESHOLD_PX) {
    pendingPan.moved = true
    isPanning.value = true
    suppressNextDeviceClick = true
  }
  if (pendingPan.moved) {
    viewport.value = {
      ...viewport.value,
      offsetX: pendingPan.offsetX + dx,
      offsetY: pendingPan.offsetY + dy,
    }
    syncViewport()
  }
}

function handlePanEnd(): void {
  if (directPanStart) {
    directPanStart = null
    lastHandledPanMoveEvent = null
    isPanning.value = false
    detachWindowPanListeners()
    scheduleClearSuppressClick()
    return
  }

  if (!pendingPan) return
  const state = pendingPan
  pendingPan = null
  lastHandledPanMoveEvent = null
  detachWindowPanListeners()

  if (state.moved) {
    isPanning.value = false
    scheduleClearSuppressClick()
    return
  }

  if (!state.startedOnDevice) {
    emit(
      'select-cell',
      state.startCell
        ? { layer: props.layer, row: state.startCell.row, column: state.startCell.column }
        : null,
    )
  }
}

function handleWindowKeyDown(evt: KeyboardEvent): void {
  if (evt.code !== 'Space' && evt.key !== ' ') return
  if (isEditableTarget(evt.target) || isEditableTarget(document.activeElement)) return
  evt.preventDefault()
  if (!isSpacePressed.value) {
    isSpacePressed.value = true
  }
}

function handleWindowKeyUp(evt: KeyboardEvent): void {
  if (evt.code !== 'Space' && evt.key !== ' ') return
  isSpacePressed.value = false
}

function handleWindowBlur(): void {
  isSpacePressed.value = false
  if (directPanStart || pendingPan || isPanning.value) {
    cancelPanState()
  }
}

function handlePointerDown(evt: MouseEvent): void {
  clearSuppressClickTimer()
  suppressNextDeviceClick = false

  // 中键、Alt+拖拽、Space+左键或抓手工具：任意位置直接平移画布
  const isDirectPanTrigger =
    evt.button === 1 ||
    evt.altKey ||
    (evt.button === 0 &&
      (isSpacePressed.value || (props.mode === 'editor' && props.tool === 'pan')))
  if (isDirectPanTrigger) {
    evt.stopPropagation()
    startDirectPan(evt)
    return
  }

  if (evt.button !== 0) return

  const isMonitorOrReadOnly = props.mode === 'monitor' || props.readOnly
  const isEditorSelect = props.mode === 'editor' && !props.readOnly && props.tool === 'select'

  // 建模器选择模式下起手点在设备上，交由 Konva 处理设备拖拽与选中
  if (isEditorSelect && renderer?.hasDeviceAt(evt.clientX, evt.clientY)) {
    return
  }

  if (isMonitorOrReadOnly || isEditorSelect) {
    const startedOnDevice = isMonitorOrReadOnly
      ? Boolean(renderer?.hasDeviceAt(evt.clientX, evt.clientY))
      : false
    const pt = startedOnDevice ? null : worldPointFromEvent(evt)
    const cell = pt ? pixelToCell(pt.x, pt.y, props.rows, props.columns) : null
    pendingPan = {
      startX: evt.clientX,
      startY: evt.clientY,
      offsetX: viewport.value.offsetX,
      offsetY: viewport.value.offsetY,
      startedOnDevice,
      startCell: cell,
      moved: false,
    }
    attachWindowPanListeners()
    return
  }

  if (renderer?.hasDeviceAt(evt.clientX, evt.clientY)) return
  const pt = worldPointFromEvent(evt)
  if (!pt) return
  const cell = pixelToCell(pt.x, pt.y, props.rows, props.columns)

  isPointerDown = true
  lastPaintedKey = ''

  if (props.tool === 'connect') {
    const edge = pixelToEdge(pt.x, pt.y, props.rows, props.columns)
    if (edge) {
      emit('toggle-edge', edge)
      connectAnchor = null
    } else if (cell) {
      connectAnchor = cell
    }
    return
  }

  if (props.tool === 'fill-rect' && cell) {
    fillPreviewRect.value = { r1: cell.row, c1: cell.column, r2: cell.row, c2: cell.column }
    redraw()
    return
  }

  if (cell) {
    applyBrushAt(cell.row, cell.column)
  }
}

function applyBrushAt(row: number, column: number): void {
  const key = `${row}:${column}`
  if (lastPaintedKey === key) return
  lastPaintedKey = key

  if (props.tool === 'eraser') {
    emit('erase-cell', { row, column })
    return
  }
  const kind = paintToolKind(props.tool)
  if (kind) {
    emit('paint-cell', { row, column, kind })
  }
}

function handlePointerMove(evt: MouseEvent): void {
  if (directPanStart || pendingPan) {
    handlePanMove(evt)
    return
  }

  if (!isPointerDown || props.readOnly || props.mode !== 'editor') return
  const pt = worldPointFromEvent(evt)
  if (!pt) return
  const cell = pixelToCell(pt.x, pt.y, props.rows, props.columns)
  if (!cell) return

  if (props.tool === 'fill-rect' && fillPreviewRect.value) {
    fillPreviewRect.value = { ...fillPreviewRect.value, r2: cell.row, c2: cell.column }
    redraw()
    return
  }

  if (props.tool === 'connect' && connectAnchor) {
    const dRow = cell.row - connectAnchor.row
    const dCol = cell.column - connectAnchor.column
    if (Math.abs(dRow) + Math.abs(dCol) === 1) {
      const direction =
        dRow === -1
          ? GRID_DIR.North
          : dRow === 1
            ? GRID_DIR.South
            : dCol === 1
              ? GRID_DIR.East
              : GRID_DIR.West
      emit('toggle-edge', { row: connectAnchor.row, column: connectAnchor.column, direction })
      connectAnchor = cell
    }
    return
  }

  applyBrushAt(cell.row, cell.column)
}

function finishEditorDraw(): void {
  if (props.tool === 'fill-rect' && fillPreviewRect.value) {
    emit('batch-fill', { ...fillPreviewRect.value })
    fillPreviewRect.value = null
    redraw()
  }
  isPointerDown = false
  connectAnchor = null
  lastPaintedKey = ''
}

function handlePointerUp(): void {
  if (directPanStart || pendingPan) {
    handlePanEnd()
  }
  finishEditorDraw()
}

function handleStageMouseLeave(): void {
  // 拖拽平移交由 window 监听持续接管，移出画布边界不中断平移
  finishEditorDraw()
}

const VALID_DEVICE_KINDS = new Set<DeviceKind>(['Shuttle', 'Conveyor', 'Lift'])

function handleDrop(evt: DragEvent): void {
  if (props.mode !== 'editor' || props.readOnly) return
  const kind = evt.dataTransfer?.getData('application/wcs-device-kind')
  if (!kind || !VALID_DEVICE_KINDS.has(kind as DeviceKind)) return
  const pt = worldPointFromEvent(evt)
  if (!pt) return
  const cell = pixelToCell(pt.x, pt.y, props.rows, props.columns)
  if (!cell) return
  emit('drop-new-device', { kind: kind as DeviceKind, row: cell.row, column: cell.column })
}

function supportsCanvas2d(): boolean {
  try {
    const testCanvas = document.createElement('canvas')
    return Boolean(testCanvas.getContext && testCanvas.getContext('2d'))
  } catch {
    return false
  }
}

onMounted(() => {
  window.addEventListener('keydown', handleWindowKeyDown)
  window.addEventListener('keyup', handleWindowKeyUp)
  window.addEventListener('blur', handleWindowBlur)

  const el = containerRef.value
  if (!el) return
  const rect = el.getBoundingClientRect()
  viewport.value = computeFitViewport(rect.width || 800, rect.height || 540, props.rows, props.columns)

  if (supportsCanvas2d()) {
    renderer = new WarehouseKonvaRenderer(el, rect.width || 800, rect.height || 540, {
      onSelectDevice: (deviceId) => emit('select-device', deviceId),
      onMoveDevice: (deviceId, row, column) => emit('move-device', { deviceId, row, column }),
      shouldSuppressClick: () => suppressNextDeviceClick,
    })
    redraw()
  }

  if (typeof ResizeObserver !== 'undefined') {
    resizeObserver = new ResizeObserver(() => {
      const r = el.getBoundingClientRect()
      renderer?.resize(r.width, r.height)
      redraw()
    })
    resizeObserver.observe(el)
  }
})

watch(
  () => [props.rows, props.columns],
  () => {
    fitToContainer()
    redraw()
  },
)

watch(
  () => [
    props.mode,
    props.layer,
    props.cells,
    props.devices,
    props.tool,
    props.selectedCell,
    props.selectedDeviceId,
    props.invalidCellKeys,
    props.readOnly,
    props.locationOverlays,
    props.liveDevices,
    props.reservations,
    props.showReservations,
  ],
  () => redraw(),
  { deep: true },
)

onBeforeUnmount(() => {
  window.removeEventListener('keydown', handleWindowKeyDown)
  window.removeEventListener('keyup', handleWindowKeyUp)
  window.removeEventListener('blur', handleWindowBlur)
  cancelPanState()
  clearSuppressClickTimer()
  resizeObserver?.disconnect()
  renderer?.destroy()
  renderer = null
})
</script>

<template>
  <div class="canvas-wrapper">
    <div
      ref="containerRef"
      class="canvas-stage"
      :class="{
        'is-panning': isPanning,
        'is-pan-ready': !isPanning && isPanReady,
      }"
      @wheel="handleWheel"
      @mousedown.capture="handlePointerDown"
      @mousemove="handlePointerMove"
      @mouseup="handlePointerUp"
      @mouseleave="handleStageMouseLeave"
      @dragover.prevent
      @drop.prevent="handleDrop"
    />

    <div class="canvas-legend">
      <span v-for="item in legendItems" :key="item.key" class="legend-chip">
        <span
          class="legend-swatch"
          :style="{ backgroundColor: item.fill, borderColor: item.stroke }"
        />
        {{ item.label }}
      </span>
      <span class="legend-chip">
        <span class="legend-line ok" /> 双向联通
      </span>
      <span class="legend-chip">
        <span class="legend-line err" /> 异常联通
      </span>
      <template v-if="props.mode === 'monitor'">
        <span class="legend-chip">
          <span class="legend-swatch monitor-occupied" /> 占用
        </span>
        <span class="legend-chip">
          <span class="legend-swatch monitor-locked" /> 锁定
        </span>
        <span class="legend-chip">
          <span class="legend-swatch monitor-reserved" /> 预留
        </span>
        <span class="legend-chip">
          <span class="legend-swatch monitor-loaded" /> 载货
        </span>
        <span class="legend-chip">
          <span class="legend-swatch monitor-hoist" /> 轿厢
        </span>
        <span class="legend-chip">
          <span class="legend-line monitor-reservation" /> 预约路径
        </span>
      </template>
    </div>

    <div class="canvas-zoom-bar">
      <span class="canvas-pan-hint">拖拽可平移</span>
      <el-button-group size="small">
        <el-button @click="zoomBy(-0.15)">-</el-button>
        <el-button data-testid="zoom-percent" @click="fitToContainer">{{ zoomPercent }}</el-button>
        <el-button @click="zoomBy(0.15)">+</el-button>
        <el-button @click="fitToContainer">适应</el-button>
      </el-button-group>
    </div>
  </div>
</template>

<style scoped>
.canvas-wrapper {
  position: relative;
  width: 100%;
  height: 100%;
  min-height: 420px;
  background: #f8fafc;
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  overflow: hidden;
  user-select: none;
}

.canvas-stage {
  width: 100%;
  height: 100%;
  cursor: crosshair;
}

.canvas-stage.is-pan-ready {
  cursor: grab;
}

.canvas-stage.is-panning {
  cursor: grabbing;
}

.canvas-legend {
  position: absolute;
  top: 10px;
  left: 12px;
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
  background: rgba(255, 255, 255, 0.92);
  border: 1px solid #e2e8f0;
  border-radius: 6px;
  padding: 6px 10px;
  font-size: 12px;
  color: #334155;
  pointer-events: none;
}

.legend-chip {
  display: inline-flex;
  align-items: center;
  gap: 5px;
}

.legend-swatch {
  width: 12px;
  height: 12px;
  border-radius: 3px;
  border: 1.5px solid;
}

.legend-line {
  width: 14px;
  height: 3px;
  border-radius: 2px;
}

.legend-line.ok {
  background: #10b981;
}

.legend-line.err {
  background: #ef4444;
}

.legend-swatch.monitor-occupied {
  background: rgba(37, 99, 235, 0.25);
  border-color: #2563eb;
}

.legend-swatch.monitor-locked {
  background: rgba(245, 158, 11, 0.3);
  border-color: #f59e0b;
}

.legend-swatch.monitor-reserved {
  background: rgba(139, 92, 246, 0.28);
  border-color: #8b5cf6;
}

.legend-swatch.monitor-loaded {
  background: #f59e0b;
  border-color: #d97706;
}

.legend-swatch.monitor-hoist {
  background: #7c3aed;
  border-color: #6d28d9;
}

.legend-line.monitor-reservation {
  background: linear-gradient(90deg, #dc2626 50%, #f97316 50%);
}

.canvas-zoom-bar {
  position: absolute;
  right: 12px;
  bottom: 12px;
  display: flex;
  align-items: center;
  gap: 8px;
}

.canvas-pan-hint {
  font-size: 12px;
  color: #64748b;
  background: rgba(255, 255, 255, 0.92);
  border: 1px solid #e2e8f0;
  border-radius: 6px;
  padding: 4px 8px;
  pointer-events: none;
}
</style>
