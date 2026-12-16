import { GRID_DIR } from '@/utils/connectivityCodec'
import type { CanvasViewport } from './types'

/** 单个网格在画布世界坐标系中的边长（像素） */
export const CELL_SIZE = 72
/** 网格外围坐标标尺留白（像素） */
export const GRID_PADDING = 44
/** 点击公共边切换联通时的边缘命中阈值（像素） */
export const EDGE_HIT_THRESHOLD = 12
/** 画布最小缩放倍率 */
export const MIN_SCALE = 0.35
/** 画布最大缩放倍率 */
export const MAX_SCALE = 2.2
/** 判定拖拽平移而非点击的位移阈值（像素） */
export const PAN_DRAG_THRESHOLD_PX = 4

/** 网格排/列坐标 */
export interface GridPoint {
  row: number
  column: number
}

/** 命中的公共边描述（已归一化为东向或南向边） */
export interface EdgeHit {
  row: number
  column: number
  direction: number
}

/** 计算指定排、列网格在画布世界坐标系中的矩形区域 */
export function cellRect(row: number, column: number) {
  return {
    x: GRID_PADDING + (column - 1) * CELL_SIZE,
    y: GRID_PADDING + (row - 1) * CELL_SIZE,
    width: CELL_SIZE,
    height: CELL_SIZE,
  }
}

/** 计算仓库网格在画布世界坐标系中的总宽高 */
export function gridWorldSize(rows: number, columns: number) {
  return {
    width: GRID_PADDING * 2 + columns * CELL_SIZE,
    height: GRID_PADDING * 2 + rows * CELL_SIZE,
  }
}

/** 将世界坐标反算为网格坐标（超出网格范围返回 null） */
export function pixelToCell(
  worldX: number,
  worldY: number,
  rows: number,
  columns: number,
): GridPoint | null {
  const col = Math.floor((worldX - GRID_PADDING) / CELL_SIZE) + 1
  const row = Math.floor((worldY - GRID_PADDING) / CELL_SIZE) + 1
  if (row < 1 || row > rows || col < 1 || col > columns) {
    return null
  }
  return { row, column: col }
}

/** 命中相邻单元格公共边，并统一归一化为东向或南向边 */
export function pixelToEdge(
  worldX: number,
  worldY: number,
  rows: number,
  columns: number,
): EdgeHit | null {
  const hit = pixelToCell(worldX, worldY, rows, columns)
  if (!hit) return null

  const rect = cellRect(hit.row, hit.column)
  const dxLeft = worldX - rect.x
  const dxRight = rect.x + rect.width - worldX
  const dyTop = worldY - rect.y
  const dyBottom = rect.y + rect.height - worldY

  const candidates: Array<{ dist: number; edge: EdgeHit }> = []
  if (dxLeft <= EDGE_HIT_THRESHOLD && hit.column > 1) {
    candidates.push({ dist: dxLeft, edge: { row: hit.row, column: hit.column - 1, direction: GRID_DIR.East } })
  }
  if (dxRight <= EDGE_HIT_THRESHOLD && hit.column < columns) {
    candidates.push({ dist: dxRight, edge: { row: hit.row, column: hit.column, direction: GRID_DIR.East } })
  }
  if (dyTop <= EDGE_HIT_THRESHOLD && hit.row > 1) {
    candidates.push({ dist: dyTop, edge: { row: hit.row - 1, column: hit.column, direction: GRID_DIR.South } })
  }
  if (dyBottom <= EDGE_HIT_THRESHOLD && hit.row < rows) {
    candidates.push({ dist: dyBottom, edge: { row: hit.row, column: hit.column, direction: GRID_DIR.South } })
  }

  if (candidates.length === 0) return null
  candidates.sort((a, b) => a.dist - b.dist)
  return candidates[0].edge
}

/** 计算将网格居中适配容器的视口缩放和平移参数 */
export function computeFitViewport(
  containerWidth: number,
  containerHeight: number,
  rows: number,
  columns: number,
): CanvasViewport {
  const safeW = Math.max(containerWidth, 200)
  const safeH = Math.max(containerHeight, 200)
  const world = gridWorldSize(rows, columns)
  const rawScale = Math.min((safeW - 24) / world.width, (safeH - 24) / world.height, 1.35)
  const scale = Math.max(MIN_SCALE, Math.min(MAX_SCALE, Number(rawScale.toFixed(2))))
  return {
    scale,
    offsetX: Math.round((safeW - world.width * scale) / 2),
    offsetY: Math.round((safeH - world.height * scale) / 2),
  }
}

/** 将浏览器客户端坐标转换为画布世界坐标 */
export function screenToWorld(
  clientX: number,
  clientY: number,
  containerRect: { left: number; top: number },
  viewport: CanvasViewport,
): { x: number; y: number } {
  return {
    x: (clientX - containerRect.left - viewport.offsetX) / viewport.scale,
    y: (clientY - containerRect.top - viewport.offsetY) / viewport.scale,
  }
}

/** 围绕容器内某锚点坐标缩放，保持锚点对应的世界坐标不动。 */
export function zoomViewportAroundPoint(
  viewport: CanvasViewport,
  targetScale: number,
  anchorX: number,
  anchorY: number,
): CanvasViewport {
  const clampedScale = Math.max(
    MIN_SCALE,
    Math.min(MAX_SCALE, Number(targetScale.toFixed(2))),
  )
  if (clampedScale === viewport.scale) {
    return viewport
  }
  const worldX = (anchorX - viewport.offsetX) / viewport.scale
  const worldY = (anchorY - viewport.offsetY) / viewport.scale
  return {
    scale: clampedScale,
    offsetX: anchorX - worldX * clampedScale,
    offsetY: anchorY - worldY * clampedScale,
  }
}
