<script setup lang="ts">
/**
 * 仓库二维画布核心组件（基于 WarehouseKonvaRenderer 封装）。
 * 双模式复用：
 * - 建模编辑模式（mode === 'editor'）：支持画笔连续涂抹、框选填充、橡皮擦、公共边/相邻格拖拽联通、
 *   设备元件拖入（'application/wcs-device-kind'）与设备同层拖拽移位；
 * - 只读监控模式（mode === 'monitor'）：禁用全部编辑手势，叠加库位占用/锁定/预留状态、设备实时运行态及预约路径。
 * 视口交互：
 * - 支持中键、Alt+拖拽、Space+左键或抓手工具直接平移，以及监控模式/选择工具下的左键平移（基于位移阈值区分点选与拖拽）；
 * - 支持鼠标滚轮围绕当前指针锚点缩放（zoomViewportAroundPoint），并通过 ResizeObserver 响应容器尺寸变化。
 */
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
    /** 画布运行模式：'editor'（建模编辑）或 'monitor'（只读监控） */
    mode: CanvasMode
    rows: number
    columns: number
    /** 当前展示楼层（1-based） */
    layer: number
    cells: LayoutCellModel[]
    devices: LayoutDeviceModel[]
    /** 建模模式下的当前激活工具 */
    tool?: EditorTool
    selectedCell?: SelectedCellCoord | null
    selectedDeviceId?: string | null
    /** 实时拓扑校验不通过的网格键集合（格式为 layer:row:column） */
    invalidCellKeys?: Set<string>
    readOnly?: boolean
    /** 监控模式叠加层：库位占用/锁定/预留状态 */
    locationOverlays?: CanvasLocationOverlay[]
    /** 监控模式叠加层：实时设备状态与坐标 */
    liveDevices?: CanvasLiveDevice[]
    /** 监控模式叠加层：路径预约边/格 */
    reservations?: CanvasReservationOverlay[]
    /** 是否绘制预约路径叠加层 */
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

/** 待决左键平移上下文：按下时先记录起点，位移超过 PAN_DRAG_THRESHOLD_PX 后才晋升为正式平移，否则松手按点选处理 */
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
// 避免同一 MouseEvent 在舞台监听器与 window 监听器之间被重复消费
let lastHandledPanMoveEvent: MouseEvent | null = null
// 平移拖拽结束后的同一事件周期内屏蔽 Konva 设备 click 回调，防止平移松手误选中设备
let suppressNextDeviceClick = false
let suppressClickTimer: number | null = null
let windowPanListening = false
// 连续涂抹去重键（`${row}:${column}`），避免指针在同一格内微移时重复提交画笔撤销记录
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

/** 判断键盘事件目标是否处于可编辑控件内，避免在输入框中按空格时误触发画布抓手 */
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

/** 将最新画布状态全量提交至 Konva 渲染器 */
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

/** 计算并应用居中适配当前容器尺寸的视口参数 */
function fitToContainer(): void {
  const el = containerRef.value
  if (!el) return
  const rect = el.getBoundingClientRect()
  viewport.value = computeFitViewport(rect.width || 800, rect.height || 540, props.rows, props.columns)
  syncViewport()
}

/** 围绕指定锚点（默认容器中心）按增量缩放视口，保持锚点对应的世界坐标在屏幕位置不变 */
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

/** 滚轮事件拦截：围绕鼠标指针在画布内的相对坐标做锚点缩放 */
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

// 延后到下一宏任务清除抑制标记，保证同一次松手触发的 Konva click 回调能读取到抑制态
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

/** 立即进入平移状态（用于中键、Alt+拖拽、Space+左键或抓手工具） */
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

/** 处理平移拖拽移动：区分直接平移与待决平移（超越阈值后晋升为平移并抑制设备点击） */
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

/** 结束平移手势：若待决平移未越过位移阈值且起手不在设备上，则按点选网格语义派发 select-cell */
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

// 窗口失焦（如 Alt+Tab 切出）时重置空格与平移态，防止切回后按键或拖拽状态卡死
function handleWindowBlur(): void {
  isSpacePressed.value = false
  if (directPanStart || pendingPan || isPanning.value) {
    cancelPanState()
  }
}

/**
 * 在捕获阶段统一分流画布指针按下事件：
 * 1. 直接平移触发器（中键 / Alt+拖拽 / Space+左键 / 抓手工具）优先接管并阻断冒泡；
 * 2. 建模器 select 工具命中设备时直接交由 Konva 接管设备选中与拖拽；
 * 3. 监控/只读模式或 select 工具其余区域进入待决平移（轻点选格、拖拽平移）；
 * 4. 其余建模绘制工具（联通、框选填充、画笔、橡皮擦）进入编辑绘制态。
 */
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
    // 若直接点在相邻格公共边上则立即翻转该边联通；否则记下起始格等待拖拽跨越相邻格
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

/** 按当前激活画笔或橡皮擦工具向目标网格派发变更（同格拖拽去重） */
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

/** 处理画布指针移动：优先推进平移，其次更新框选预览、相邻格拖拽联通或连续涂抹 */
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
    // 仅当指针跨越到曼哈顿距离为 1 的正交邻格时切换公共边，并推进锚点以支持连续划线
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

/** 处理从元件箱拖入画布的设备放置事件，仅接受已白名单校验的设备类型 */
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

/** 探测当前环境是否支持 Canvas 2D（避免 jsdom 单测环境中实例化 Konva 报错） */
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

  // 容器尺寸变化时同步更新 Konva Stage 宽高并重绘，适应侧栏折叠与弹性布局变更
  if (typeof ResizeObserver !== 'undefined') {
    resizeObserver = new ResizeObserver(() => {
      const r = el.getBoundingClientRect()
      renderer?.resize(r.width, r.height)
      redraw()
    })
    resizeObserver.observe(el)
  }
})

// 仓库行列尺寸变更后重新计算居中适配视口，避免网格缩放越界或偏离视区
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
  // 卸载时回收全局键盘/失焦监听、点击抑制定时器（suppressClickTimer）、ResizeObserver 和 Konva Stage 实例，防止事件与显存泄漏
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
