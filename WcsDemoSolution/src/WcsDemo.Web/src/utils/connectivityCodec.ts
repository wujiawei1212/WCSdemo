import type { GridCellKind } from '@/types/layout'

/** 四向网格联通位掩码常量（与后端 GridDirection 枚举保持一致） */
export const GRID_DIR = {
  None: 0,
  North: 1,
  East: 2,
  South: 4,
  West: 8,
} as const

/** 四向联通位掩码联合类型 */
export type GridDirectionFlag = (typeof GRID_DIR)[keyof typeof GRID_DIR]

/** 四向全通位掩码（North | East | South | West = 15） */
export const ALL_GRID_DIRS = GRID_DIR.North | GRID_DIR.East | GRID_DIR.South | GRID_DIR.West

/** 四个正交方向的元数据表（含中文标签、反方向掩码及排/列坐标增量） */
export const DIRECTION_LIST: ReadonlyArray<{
  flag: number
  name: 'North' | 'East' | 'South' | 'West'
  label: string
  opposite: number
  dRow: number
  dCol: number
}> = [
  { flag: GRID_DIR.North, name: 'North', label: '北（上）', opposite: GRID_DIR.South, dRow: -1, dCol: 0 },
  { flag: GRID_DIR.East, name: 'East', label: '东（右）', opposite: GRID_DIR.West, dRow: 0, dCol: 1 },
  { flag: GRID_DIR.South, name: 'South', label: '南（下）', opposite: GRID_DIR.North, dRow: 1, dCol: 0 },
  { flag: GRID_DIR.West, name: 'West', label: '西（左）', opposite: GRID_DIR.East, dRow: 0, dCol: -1 },
]

const NAME_TO_FLAG: Record<string, number> = {
  none: GRID_DIR.None,
  north: GRID_DIR.North,
  east: GRID_DIR.East,
  south: GRID_DIR.South,
  west: GRID_DIR.West,
}

/** 将四向位掩码编码为后端布局 DTO 期望的逗号分隔方向字符串（无联通返回 `'None'`） */
export function formatGridDirection(mask: number): string {
  const clean = mask & ALL_GRID_DIRS
  if (clean === 0) return 'None'
  return DIRECTION_LIST.filter((d) => (clean & d.flag) !== 0)
    .map((d) => d.name)
    .join(', ')
}

/** 解析字符串、数组或数值形式的联通方向为 4-bit 位掩码 */
export function parseGridDirection(raw: string | string[] | number | null | undefined): number {
  if (typeof raw === 'number' && Number.isFinite(raw)) {
    return raw & ALL_GRID_DIRS
  }
  const tokens = Array.isArray(raw)
    ? raw
    : typeof raw === 'string'
      ? raw.split(',')
      : []

  let mask = 0
  for (const token of tokens) {
    const flag = NAME_TO_FLAG[token.trim().toLowerCase()]
    if (flag !== undefined) {
      mask |= flag
    }
  }
  return mask & ALL_GRID_DIRS
}

/** 获取指定单向掩码对应的反方向位标志 */
export function oppositeDirection(flag: number): number {
  const found = DIRECTION_LIST.find((d) => d.flag === flag)
  return found ? found.opposite : GRID_DIR.None
}

/** 获取指定单向掩码对应的排/列坐标增量 */
export function directionDelta(flag: number): { dRow: number; dCol: number } {
  const found = DIRECTION_LIST.find((d) => d.flag === flag)
  return found ? { dRow: found.dRow, dCol: found.dCol } : { dRow: 0, dCol: 0 }
}

/** 按仓库网格尺寸裁剪越界方向的联通位，防止边界格向外产生悬空联通 */
export function clampConnectivityToBounds(
  mask: number,
  row: number,
  col: number,
  rows: number,
  cols: number,
): number {
  let result = mask & ALL_GRID_DIRS
  if (row <= 1) result &= ~GRID_DIR.North
  if (row >= rows) result &= ~GRID_DIR.South
  if (col <= 1) result &= ~GRID_DIR.West
  if (col >= cols) result &= ~GRID_DIR.East
  return result
}

/** 根据单元格类型返回默认联通掩码（货位默认仅东西互通，其余类型默认四向全通）并做边界裁剪 */
export function defaultConnectivityForKind(
  kind: GridCellKind,
  row: number,
  col: number,
  rows: number,
  cols: number,
): number {
  // 货位（Location）在典型密集库巷道设计中仅沿主巷道东西通行，避免穿梭车横向穿库位串扰
  const base = kind === 'Location' ? GRID_DIR.East | GRID_DIR.West : ALL_GRID_DIRS
  return clampConnectivityToBounds(base, row, col, rows, cols)
}

/** 格式化标准库位编码（`R{row}-C{col:02d}-L{layer:02d}`） */
export function formatLocationCode(row: number, column: number, layer: number): string {
  const c = String(column).padStart(2, '0')
  const l = String(layer).padStart(2, '0')
  return `R${row}-C${c}-L${l}`
}
