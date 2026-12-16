import Konva from 'konva'
import type { LayoutCellModel, LayoutDeviceModel } from '@/types/layout'
import type { DeviceChargingState } from '@/types/realtime'
import { DIRECTION_LIST, GRID_DIR } from '@/utils/connectivityCodec'
import { cellKey } from '@/utils/layoutValidator'
import { CELL_SIZE, GRID_PADDING, cellRect, pixelToCell } from './geometry'
import {
  CELL_KIND_META,
  type CanvasRenderState,
  type CanvasReservationOverlay,
  type CanvasViewport,
} from './types'

const RESERVATION_STYLE: Record<
  CanvasReservationOverlay['kind'],
  { stroke: string; dash?: number[] }
> = {
  Physical: { stroke: '#dc2626' },
  Window: { stroke: '#f97316', dash: [6, 3] },
  Exclusive: { stroke: '#7c3aed', dash: [3, 3] },
}

/** 渲染器向宿主 Vue 组件回传的设备交互回调 */
export interface RendererCallbacks {
  onSelectDevice: (deviceId: string) => void
  onMoveDevice: (deviceId: string, row: number, column: number) => void
  shouldSuppressClick?: () => boolean
}

/** 2D Konva 仓库画布渲染器（四图层：网格、监控叠加、设备、框选预览） */
export class WarehouseKonvaRenderer {
  private readonly stage: Konva.Stage
  private readonly gridLayer: Konva.Layer
  private readonly overlayLayer: Konva.Layer
  private readonly deviceLayer: Konva.Layer
  private readonly previewLayer: Konva.Layer
  private readonly callbacks: RendererCallbacks
  private lastState: CanvasRenderState | null = null
  // 记录监控模式下各设备上一帧画布坐标与楼层，同层移动时用于触发平滑 Tween 补间动画
  private readonly lastDeviceCoords = new Map<string, { x: number; y: number; layer: number }>()
  private activeTweens: Konva.Tween[] = []

  constructor(container: HTMLDivElement, width: number, height: number, callbacks: RendererCallbacks) {
    this.callbacks = callbacks
    this.stage = new Konva.Stage({ container, width, height })
    this.gridLayer = new Konva.Layer()
    this.overlayLayer = new Konva.Layer()
    this.deviceLayer = new Konva.Layer()
    this.previewLayer = new Konva.Layer()
    this.stage.add(this.gridLayer, this.overlayLayer, this.deviceLayer, this.previewLayer)
  }

  /** 获取底层 Konva Stage 实例 */
  getStage(): Konva.Stage {
    return this.stage
  }

  /** 判断浏览器客户端坐标是否命中可交互设备节点，避免画布背景点击误触发单元格操作 */
  hasDeviceAt(clientX: number, clientY: number): boolean {
    if (!this.deviceLayer.listening()) return false
    const rect = this.stage.container().getBoundingClientRect()
    return Boolean(
      this.deviceLayer.getIntersection({
        x: clientX - rect.left,
        y: clientY - rect.top,
      }),
    )
  }

  /** 调整 Konva Stage 画布尺寸（兜底最小 100px 避免容器折叠报错） */
  resize(width: number, height: number): void {
    this.stage.width(Math.max(width, 100))
    this.stage.height(Math.max(height, 100))
  }

  /** 应用视口缩放与平移变换 */
  setViewport(viewport: CanvasViewport): void {
    this.stage.scale({ x: viewport.scale, y: viewport.scale })
    this.stage.position({ x: viewport.offsetX, y: viewport.offsetY })
    this.stage.batchDraw()
  }

  /** 按当前状态全量重绘四个画布图层 */
  render(state: CanvasRenderState): void {
    this.lastState = state
    this.renderGrid(state)
    this.renderOverlays(state)
    this.renderDevices(state)
    this.renderPreview(state)
  }

  private renderGrid(state: CanvasRenderState): void {
    this.gridLayer.destroyChildren()

    // 排/列坐标标尺
    for (let col = 1; col <= state.columns; col++) {
      const r = cellRect(1, col)
      this.gridLayer.add(
        new Konva.Text({
          x: r.x,
          y: GRID_PADDING - 24,
          width: CELL_SIZE,
          align: 'center',
          text: `C${String(col).padStart(2, '0')}`,
          fontSize: 12,
          fontStyle: 'bold',
          fill: '#64748b',
          listening: false,
        }),
      )
    }

    for (let row = 1; row <= state.rows; row++) {
      const r = cellRect(row, 1)
      this.gridLayer.add(
        new Konva.Text({
          x: 6,
          y: r.y + CELL_SIZE / 2 - 7,
          width: GRID_PADDING - 12,
          align: 'right',
          text: `R${row}`,
          fontSize: 12,
          fontStyle: 'bold',
          fill: '#64748b',
          listening: false,
        }),
      )
    }

    const layerCells = state.cells.filter((c) => c.layer === state.layer)

    const cellMap = new Map<string, LayoutCellModel>()
    for (const c of layerCells) {
      cellMap.set(`${c.row}:${c.column}`, c)
    }

    // 绘制网格单元
    for (const cell of layerCells) {
      const rect = cellRect(cell.row, cell.column)
      const meta = CELL_KIND_META[cell.kind]
      const isSelected =
        state.selectedCell?.layer === cell.layer &&
        state.selectedCell?.row === cell.row &&
        state.selectedCell?.column === cell.column
      const isInvalid = state.invalidCellKeys.has(cellKey(cell.layer, cell.row, cell.column))

      this.gridLayer.add(
        new Konva.Rect({
          x: rect.x + 4,
          y: rect.y + 4,
          width: CELL_SIZE - 8,
          height: CELL_SIZE - 8,
          cornerRadius: 8,
          fill: meta.fill,
          stroke: isInvalid ? '#ef4444' : isSelected ? '#2563eb' : meta.stroke,
          strokeWidth: isInvalid || isSelected ? 2.5 : 1.2,
          dash: isInvalid ? [5, 3] : undefined,
          listening: false,
        }),
      )

      this.gridLayer.add(
        new Konva.Text({
          x: rect.x + 6,
          y: rect.y + 9,
          width: CELL_SIZE - 12,
          align: 'center',
          text: meta.shortLabel,
          fontSize: 11,
          fontStyle: 'bold',
          fill: meta.textColor,
          listening: false,
        }),
      )

      this.gridLayer.add(
        new Konva.Text({
          x: rect.x + 6,
          y: rect.y + CELL_SIZE - 19,
          width: CELL_SIZE - 12,
          align: 'center',
          text: `${cell.row}-${cell.column}`,
          fontSize: 10,
          fill: '#94a3b8',
          listening: false,
        }),
      )
    }

    // 绘制四向联通通道线（对称绿色通道；单向不对称或越界红色虚线预警）
    for (const cell of layerCells) {
      const rect = cellRect(cell.row, cell.column)
      const cx = rect.x + CELL_SIZE / 2
      const cy = rect.y + CELL_SIZE / 2

      for (const dir of DIRECTION_LIST) {
        if ((cell.connectivity & dir.flag) === 0) continue
        const nRow = cell.row + dir.dRow
        const nCol = cell.column + dir.dCol
        const neighbor = cellMap.get(`${nRow}:${nCol}`)
        const isSymmetric = Boolean(neighbor && (neighbor.connectivity & dir.opposite) !== 0)

        // 对称边仅由 East / South 方向绘制一次，避免重叠
        if (isSymmetric && (dir.flag === GRID_DIR.North || dir.flag === GRID_DIR.West)) {
          continue
        }

        const edgeX = cx + dir.dCol * (CELL_SIZE / 2)
        const edgeY = cy + dir.dRow * (CELL_SIZE / 2)

        if (isSymmetric) {
          this.gridLayer.add(
            new Konva.Line({
              points: [
                edgeX - dir.dCol * 11,
                edgeY - dir.dRow * 11,
                edgeX + dir.dCol * 11,
                edgeY + dir.dRow * 11,
              ],
              stroke: '#10b981',
              strokeWidth: 4,
              lineCap: 'round',
              listening: false,
            }),
          )
        } else {
          this.gridLayer.add(
            new Konva.Line({
              points: [cx + dir.dCol * 16, cy + dir.dRow * 16, edgeX, edgeY],
              stroke: '#ef4444',
              strokeWidth: 3,
              dash: [4, 3],
              listening: false,
            }),
          )
        }
      }
    }

    this.gridLayer.batchDraw()
  }

  private renderOverlays(state: CanvasRenderState): void {
    this.overlayLayer.destroyChildren()

    // 阶段 7 监控模式：库位占用色块
    if (state.locationOverlays && state.locationOverlays.length > 0) {
      const colorByStatus: Record<string, string> = {
        Occupied: 'rgba(37, 99, 235, 0.25)',
        Locked: 'rgba(245, 158, 11, 0.3)',
        Reserved: 'rgba(139, 92, 246, 0.28)',
        Disabled: 'rgba(100, 116, 139, 0.35)',
      }
      for (const ov of state.locationOverlays) {
        const rect = cellRect(ov.row, ov.column)
        const color = colorByStatus[ov.status]
        if (color) {
          this.overlayLayer.add(
            new Konva.Rect({
              x: rect.x + 8,
              y: rect.y + 8,
              width: CELL_SIZE - 16,
              height: CELL_SIZE - 16,
              cornerRadius: 6,
              fill: color,
              listening: false,
            }),
          )
        }
        if (ov.bufferOccupiedCount && ov.bufferOccupiedCount > 0) {
          const badge = new Konva.Group({
            x: rect.x + 6,
            y: rect.y + CELL_SIZE - 20,
            name: 'buffer-badge',
            listening: false,
          })
          badge.add(
            new Konva.Rect({
              width: 44,
              height: 14,
              cornerRadius: 4,
              fill: '#f59e0b',
              stroke: '#ffffff',
              strokeWidth: 1,
            }),
          )
          badge.add(
            new Konva.Text({
              x: 0,
              y: 2,
              width: 44,
              align: 'center',
              text: `暂存 ${ov.bufferOccupiedCount}`,
              fontSize: 9,
              fontStyle: 'bold',
              fill: '#ffffff',
            }),
          )
          this.overlayLayer.add(badge)
        }
      }
    }

    // 阶段 7 监控模式：预约路径调试开关
    if (state.showReservations && state.reservations && state.reservations.length > 0) {
      for (const res of state.reservations) {
        const rect = cellRect(res.row, res.column)
        const resStyle = RESERVATION_STYLE[res.kind]
        this.overlayLayer.add(
          new Konva.Rect({
            x: rect.x + 3,
            y: rect.y + 3,
            width: CELL_SIZE - 6,
            height: CELL_SIZE - 6,
            cornerRadius: 8,
            stroke: resStyle.stroke,
            strokeWidth: 2,
            dash: resStyle.dash,
            listening: false,
          }),
        )
      }
    }

    this.overlayLayer.batchDraw()
  }

  private clearActiveTweens(): void {
    for (const tween of this.activeTweens) {
      tween.destroy()
    }
    this.activeTweens = []
  }

  private renderDevices(state: CanvasRenderState): void {
    this.clearActiveTweens()
    this.deviceLayer.destroyChildren()
    if (state.mode !== 'monitor') {
      this.lastDeviceCoords.clear()
    }
    const canInteractWithDevices =
      state.mode === 'monitor' || state.readOnly || state.tool === 'select'
    this.deviceLayer.listening(canInteractWithDevices)
    const canDrag = state.mode === 'editor' && !state.readOnly && state.tool === 'select'

    // 建模模式按布局设备绘制；监控模式优先叠加 liveDevices
    const list: Array<{
      deviceId: string
      kind: LayoutDeviceModel['kind']
      row: number
      column: number
      battery: number | null
      chargingState?: DeviceChargingState
      isLoaded: boolean
      inHoist: boolean
      hoistLayer?: number | null
      isFault: boolean
      isLowBattery: boolean
      isWaitingAlert: boolean
      waitingPickup: boolean
    }> =
      state.mode === 'monitor' && state.liveDevices
        ? state.liveDevices
            .filter((d) => d.kind === 'Lift' || d.layer === state.layer)
            .map((d) => ({
              deviceId: d.deviceId,
              kind: d.kind,
              row: d.row,
              column: d.column,
              battery: d.batteryLevel,
              chargingState: d.chargingState,
              isLoaded: d.isLoaded,
              inHoist: d.inHoist,
              hoistLayer: d.hoistLayer,
              isFault: d.state === 'Fault' || d.state === 'Offline',
              isLowBattery: Boolean(d.isLowBattery),
              isWaitingAlert: Boolean(d.isWaitingAlert),
              waitingPickup: Boolean(d.waitingPickup),
            }))
        : state.devices
            .filter((d) => d.kind === 'Lift' || d.layer === state.layer)
            .map((d) => ({
              deviceId: d.deviceId,
              kind: d.kind,
              row: d.row,
              column: d.column,
              battery: d.initialBattery,
              chargingState: undefined,
              isLoaded: false,
              inHoist: false,
              hoistLayer: null,
              isFault: false,
              isLowBattery: false,
              isWaitingAlert: false,
              waitingPickup: false,
            }))

    // 同格多设备微偏移避免完全遮挡
    const countByCell = new Map<string, number>()

    for (const dev of list) {
      const key = `${dev.row}:${dev.column}`
      const idx = countByCell.get(key) ?? 0
      countByCell.set(key, idx + 1)

      const rect = cellRect(dev.row, dev.column)
      const cx = rect.x + CELL_SIZE / 2 + (idx % 2 === 1 ? 10 : 0)
      const cy = rect.y + CELL_SIZE / 2 + (idx > 0 ? 6 : 0)
      const isSelected = state.selectedDeviceId === dev.deviceId

      const group = new Konva.Group({
        x: cx,
        y: cy,
        draggable: canDrag,
      })

      const fill =
        dev.isFault
          ? '#dc2626'
          : dev.kind === 'Shuttle'
            ? '#0284c7'
            : dev.kind === 'Lift'
              ? '#7c3aed'
              : '#0f766e'

      if (dev.isLowBattery || dev.isWaitingAlert || dev.isFault) {
        group.add(
          new Konva.Circle({
            radius: 26,
            stroke: '#ef4444',
            strokeWidth: 2,
            dash: [4, 3],
            name: 'alert-halo',
            listening: false,
          }),
        )
      }

      if (dev.kind === 'Shuttle') {
        if (dev.chargingState === 'Charging') {
          group.add(
            new Konva.Circle({
              radius: 25,
              stroke: '#10b981',
              strokeWidth: 2,
              name: 'charging-halo',
              listening: false,
            }),
          )
        }
        if (dev.inHoist) {
          group.add(
            new Konva.Circle({
              radius: 24,
              stroke: '#7c3aed',
              strokeWidth: 2,
              dash: [4, 3],
              listening: false,
            }),
          )
        }
        group.add(
          new Konva.Circle({
            radius: 17,
            fill,
            stroke: isSelected ? '#facc15' : '#ffffff',
            strokeWidth: isSelected ? 3 : 2,
          }),
        )
        if (dev.battery !== null) {
          const ratio = Math.max(0, Math.min(1, dev.battery / 100))
          group.add(
            new Konva.Arc({
              innerRadius: 19,
              outerRadius: 22,
              angle: 360 * ratio,
              rotation: -90,
              fill: dev.battery <= 20 ? '#ef4444' : '#22c55e',
              listening: false,
            }),
          )
        }
        if (dev.isLoaded) {
          group.add(
            new Konva.Rect({
              x: -6,
              y: -6,
              width: 12,
              height: 12,
              fill: '#f59e0b',
              stroke: '#ffffff',
              strokeWidth: 1,
              listening: false,
            }),
          )
        }
        if (dev.inHoist) {
          const badge = new Konva.Group({
            x: 10,
            y: -22,
            name: 'in-hoist-badge',
            listening: false,
          })
          badge.add(
            new Konva.Rect({
              width: 14,
              height: 14,
              cornerRadius: 4,
              fill: '#7c3aed',
              stroke: '#ffffff',
              strokeWidth: 1,
            }),
          )
          badge.add(
            new Konva.Text({
              x: 0,
              y: 2,
              width: 14,
              align: 'center',
              text: '轿',
              fontSize: 9,
              fontStyle: 'bold',
              fill: '#ffffff',
            }),
          )
          group.add(badge)
        }
      } else {
        if (dev.kind === 'Conveyor' && dev.waitingPickup) {
          group.add(
            new Konva.Rect({
              x: -24,
              y: -17,
              width: 48,
              height: 34,
              cornerRadius: 8,
              stroke: '#ea580c',
              strokeWidth: 2.5,
              dash: [4, 2],
              name: 'waiting-pickup-ring',
              listening: false,
            }),
          )
        }
        group.add(
          new Konva.Rect({
            x: -20,
            y: -13,
            width: 40,
            height: 26,
            cornerRadius: 6,
            fill,
            stroke: isSelected ? '#facc15' : '#ffffff',
            strokeWidth: isSelected ? 3 : 1.5,
          }),
        )
        if (dev.kind === 'Conveyor' && dev.isLoaded) {
          group.add(
            new Konva.Rect({
              x: -18,
              y: -21,
              width: 16,
              height: 10,
              cornerRadius: 2,
              fill: '#f59e0b',
              stroke: '#92400e',
              strokeWidth: 1.5,
              name: 'conveyor-cargo',
              listening: false,
            }),
          )
        }
        if (dev.kind === 'Conveyor' && dev.waitingPickup) {
          const pickupBadge = new Konva.Group({
            x: 2,
            y: -23,
            name: 'waiting-pickup-badge',
            listening: false,
          })
          pickupBadge.add(
            new Konva.Rect({
              width: 24,
              height: 14,
              cornerRadius: 4,
              fill: '#ea580c',
              stroke: '#ffffff',
              strokeWidth: 1,
            }),
          )
          pickupBadge.add(
            new Konva.Text({
              x: 0,
              y: 2,
              width: 24,
              align: 'center',
              text: '待搬',
              fontSize: 9,
              fontStyle: 'bold',
              fill: '#ffffff',
            }),
          )
          group.add(pickupBadge)
        }
        if (dev.kind === 'Lift' && typeof dev.hoistLayer === 'number') {
          const layerBadge = new Konva.Group({
            x: 6,
            y: -21,
            name: 'lift-layer-badge',
            listening: false,
          })
          layerBadge.add(
            new Konva.Rect({
              width: 20,
              height: 14,
              cornerRadius: 4,
              fill: dev.hoistLayer === state.layer ? '#10b981' : '#475569',
              stroke: '#ffffff',
              strokeWidth: 1,
            }),
          )
          layerBadge.add(
            new Konva.Text({
              x: 0,
              y: 2,
              width: 20,
              align: 'center',
              text: `L${dev.hoistLayer}`,
              fontSize: 9,
              fontStyle: 'bold',
              fill: '#ffffff',
            }),
          )
          group.add(layerBadge)
        }
      }

      group.add(
        new Konva.Text({
          x: -26,
          y: -5,
          width: 52,
          align: 'center',
          text: dev.deviceId.replace('SHUTTLE-', 'S').replace('LIFT-', 'L').replace('CONVEYOR-', 'C'),
          fontSize: 10,
          fontStyle: 'bold',
          fill: '#ffffff',
          listening: false,
        }),
      )

      group.on('mousedown touchstart', (evt) => {
        if (!canDrag) return
        evt.cancelBubble = true
        evt.evt?.stopPropagation?.()
      })

      group.on('click tap', (evt) => {
        // Konva 在原生 mouseup/touchend 内合成 click/tap，仅阻止 Konva 内部冒泡，不能调用 evt.evt.stopPropagation() 吞掉原生松手事件
        evt.cancelBubble = true
        if (this.callbacks.shouldSuppressClick?.()) return
        this.callbacks.onSelectDevice(dev.deviceId)
      })

      if (canDrag) {
        group.on('dragend', () => {
          const current = this.lastState
          if (!current) return
          const target = pixelToCell(group.x(), group.y(), current.rows, current.columns)
          if (target && (target.row !== dev.row || target.column !== dev.column)) {
            this.callbacks.onMoveDevice(dev.deviceId, target.row, target.column)
          } else {
            this.renderDevices(current)
          }
        })
      }

      this.deviceLayer.add(group)

      if (state.mode === 'monitor') {
        const prev = this.lastDeviceCoords.get(dev.deviceId)
        if (prev && prev.layer === state.layer && (prev.x !== cx || prev.y !== cy)) {
          if (typeof window !== 'undefined' && typeof window.requestAnimationFrame === 'function') {
            group.position({ x: prev.x, y: prev.y })
            try {
              const tween = new Konva.Tween({
                node: group,
                x: cx,
                y: cy,
                duration: 0.35,
                easing: Konva.Easings.EaseInOut,
              })
              tween.play()
              this.activeTweens.push(tween)
            } catch {
              group.position({ x: cx, y: cy })
            }
          }
        }
        this.lastDeviceCoords.set(dev.deviceId, { x: cx, y: cy, layer: state.layer })
      }
    }

    this.deviceLayer.batchDraw()
  }

  private renderPreview(state: CanvasRenderState): void {
    this.previewLayer.destroyChildren()
    const preview = state.fillPreviewRect
    if (preview) {
      const minR = Math.min(preview.r1, preview.r2)
      const maxR = Math.max(preview.r1, preview.r2)
      const minC = Math.min(preview.c1, preview.c2)
      const maxC = Math.max(preview.c1, preview.c2)
      const tl = cellRect(minR, minC)
      const br = cellRect(maxR, maxC)
      this.previewLayer.add(
        new Konva.Rect({
          x: tl.x,
          y: tl.y,
          width: br.x + CELL_SIZE - tl.x,
          height: br.y + CELL_SIZE - tl.y,
          fill: 'rgba(37, 99, 235, 0.14)',
          stroke: '#2563eb',
          strokeWidth: 2,
          dash: [6, 4],
          listening: false,
        }),
      )
    }
    this.previewLayer.batchDraw()
  }

  /** 销毁活跃补间并释放 Konva Stage 占用的 DOM/事件资源 */
  destroy(): void {
    this.clearActiveTweens()
    this.lastDeviceCoords.clear()
    this.stage.destroy()
  }
}
