import { describe, it, expect } from 'vitest'
import {
  CELL_SIZE,
  GRID_PADDING,
  MIN_SCALE,
  MAX_SCALE,
  PAN_DRAG_THRESHOLD_PX,
  cellRect,
  pixelToCell,
  pixelToEdge,
  computeFitViewport,
  screenToWorld,
  zoomViewportAroundPoint,
} from '@/components/warehouse-canvas/geometry'
import { GRID_DIR } from '@/utils/connectivityCodec'

describe('warehouse-canvas 几何坐标与命中计算', () => {
  it('cellRect 与 pixelToCell 互逆且忽略画布外坐标', () => {
    const rect = cellRect(2, 3)
    expect(pixelToCell(rect.x + rect.width / 2, rect.y + rect.height / 2, 3, 4)).toEqual({
      row: 2,
      column: 3,
    })
    expect(pixelToCell(5, 5, 3, 4)).toBeNull()
    expect(pixelToCell(GRID_PADDING + CELL_SIZE * 5, GRID_PADDING + 10, 3, 4)).toBeNull()
  })

  it('pixelToEdge 精准识别相邻格公共边（东边与南边）', () => {
    const r1c1 = cellRect(1, 1)
    // 点击 (1,1) 右边界附近（与 (1,2) 公共边）
    const eastEdge = pixelToEdge(r1c1.x + r1c1.width - 2, r1c1.y + r1c1.height / 2, 3, 4)
    expect(eastEdge).toEqual({ row: 1, column: 1, direction: GRID_DIR.East })

    // 点击 (1,1) 下边界附近（与 (2,1) 公共边）
    const southEdge = pixelToEdge(r1c1.x + r1c1.width / 2, r1c1.y + r1c1.height - 2, 3, 4)
    expect(southEdge).toEqual({ row: 1, column: 1, direction: GRID_DIR.South })

    // 点击 (1,2) 左边界附近应归一到 (1,1) 东边
    const r1c2 = cellRect(1, 2)
    const westEdge = pixelToEdge(r1c2.x + 2, r1c2.y + r1c2.height / 2, 3, 4)
    expect(westEdge).toEqual({ row: 1, column: 1, direction: GRID_DIR.East })

    // 点击 (2,1) 上边界附近应归一到 (1,1) 南边
    const r2c1 = cellRect(2, 1)
    const northEdge = pixelToEdge(r2c1.x + r2c1.width / 2, r2c1.y + 2, 3, 4)
    expect(northEdge).toEqual({ row: 1, column: 1, direction: GRID_DIR.South })

    // 点击网格中心不触发边缘命中
    expect(pixelToEdge(r1c1.x + r1c1.width / 2, r1c1.y + r1c1.height / 2, 3, 4)).toBeNull()
  })

  it('computeFitViewport 将网格居中适配容器并限制合理缩放比例', () => {
    const vp = computeFitViewport(800, 600, 4, 6)
    expect(vp.scale).toBeGreaterThan(0.25)
    expect(vp.scale).toBeLessThanOrEqual(1.6)
    expect(Number.isFinite(vp.offsetX)).toBe(true)
    expect(Number.isFinite(vp.offsetY)).toBe(true)
  })

  it('screenToWorld 按容器偏移与视口缩放准确反算世界坐标', () => {
    const world = screenToWorld(
      250,
      190,
      { left: 50, top: 30 },
      { scale: 2, offsetX: 20, offsetY: 10 },
    )
    expect(world).toEqual({ x: 90, y: 75 })
  })

  it('PAN_DRAG_THRESHOLD_PX 应不小于 3 像素以避免点击抖动误判拖拽', () => {
    expect(PAN_DRAG_THRESHOLD_PX).toBeGreaterThanOrEqual(3)
    expect(PAN_DRAG_THRESHOLD_PX).toBe(4)
  })

  it('zoomViewportAroundPoint 围绕锚点缩放时保持锚点世界坐标不变并钳位缩放范围', () => {
    const initial = { scale: 1, offsetX: 40, offsetY: 30 }
    const anchorX = 240
    const anchorY = 180
    const worldBefore = screenToWorld(anchorX, anchorY, { left: 0, top: 0 }, initial)

    const zoomedIn = zoomViewportAroundPoint(initial, 1.5, anchorX, anchorY)
    expect(zoomedIn.scale).toBe(1.5)
    const worldAfter = screenToWorld(anchorX, anchorY, { left: 0, top: 0 }, zoomedIn)
    expect(worldAfter.x).toBeCloseTo(worldBefore.x, 6)
    expect(worldAfter.y).toBeCloseTo(worldBefore.y, 6)

    // 超出上下界时钳位至 [MIN_SCALE, MAX_SCALE]
    const clampedMax = zoomViewportAroundPoint(initial, MAX_SCALE + 5, anchorX, anchorY)
    expect(clampedMax.scale).toBe(MAX_SCALE)
    const worldAtMax = screenToWorld(anchorX, anchorY, { left: 0, top: 0 }, clampedMax)
    expect(worldAtMax.x).toBeCloseTo(worldBefore.x, 6)
    expect(worldAtMax.y).toBeCloseTo(worldBefore.y, 6)

    const clampedMin = zoomViewportAroundPoint(initial, 0.01, anchorX, anchorY)
    expect(clampedMin.scale).toBe(MIN_SCALE)
    const worldAtMin = screenToWorld(anchorX, anchorY, { left: 0, top: 0 }, clampedMin)
    expect(worldAtMin.x).toBeCloseTo(worldBefore.x, 6)
    expect(worldAtMin.y).toBeCloseTo(worldBefore.y, 6)

    // 目标缩放与当前一致时直接原样返回视口
    const unchanged = zoomViewportAroundPoint(initial, 1, anchorX, anchorY)
    expect(unchanged).toBe(initial)
  })
})
