import type { GridCellKind } from '@/types/layout'

export const GRID_DIR = {
  None: 0,
  North: 1,
  East: 2,
  South: 4,
  West: 8,
} as const

export type GridDirectionFlag = (typeof GRID_DIR)[keyof typeof GRID_DIR]

export const ALL_GRID_DIRS = GRID_DIR.North | GRID_DIR.East | GRID_DIR.South | GRID_DIR.West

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

export function formatGridDirection(mask: number): string {
  const clean = mask & ALL_GRID_DIRS
  if (clean === 0) return 'None'
  return DIRECTION_LIST.filter((d) => (clean & d.flag) !== 0)
    .map((d) => d.name)
    .join(', ')
}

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

export function oppositeDirection(flag: number): number {
  const found = DIRECTION_LIST.find((d) => d.flag === flag)
  return found ? found.opposite : GRID_DIR.None
}

export function directionDelta(flag: number): { dRow: number; dCol: number } {
  const found = DIRECTION_LIST.find((d) => d.flag === flag)
  return found ? { dRow: found.dRow, dCol: found.dCol } : { dRow: 0, dCol: 0 }
}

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

export function defaultConnectivityForKind(
  kind: GridCellKind,
  row: number,
  col: number,
  rows: number,
  cols: number,
): number {
  const base = kind === 'Location' ? GRID_DIR.East | GRID_DIR.West : ALL_GRID_DIRS
  return clampConnectivityToBounds(base, row, col, rows, cols)
}

export function formatLocationCode(row: number, column: number, layer: number): string {
  const c = String(column).padStart(2, '0')
  const l = String(layer).padStart(2, '0')
  return `R${row}-C${c}-L${l}`
}
