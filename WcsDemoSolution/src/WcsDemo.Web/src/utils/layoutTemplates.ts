import type {
  DeviceKind,
  GridCellKind,
  LayoutBufferModel,
  LayoutCellModel,
  LayoutChargingStationModel,
  LayoutDeviceModel,
  LayoutDraftModel,
} from '@/types/layout'
import { ALL_GRID_DIRS, clampConnectivityToBounds, GRID_DIR } from './connectivityCodec'
import { cellKey } from './layoutValidator'

/** 标准演示模板创建选项 */
export interface StarterLayoutOptions {
  warehouseName?: string
  rows?: number
  columns?: number
  layers?: number
}

const BASE_PORT_BY_KIND: Record<DeviceKind, number> = {
  Shuttle: 5101,
  Conveyor: 5201,
  Lift: 5301,
}

const PREFIX_BY_KIND: Record<DeviceKind, string> = {
  Shuttle: 'SHUTTLE',
  Conveyor: 'CONVEYOR',
  Lift: 'LIFT',
}

/** 根据设备类型生成下一个未占用的仿真端口号 */
export function nextAvailablePort(devices: readonly LayoutDeviceModel[], kind: DeviceKind): number {
  const used = new Set(devices.map((d) => d.port))
  let port = BASE_PORT_BY_KIND[kind]
  while (used.has(port)) {
    port++
  }
  return port
}

/** 根据设备类型生成下一个不重复的设备编号 */
export function nextDeviceId(devices: readonly LayoutDeviceModel[], kind: DeviceKind): string {
  const prefix = PREFIX_BY_KIND[kind]
  const used = new Set(devices.map((d) => d.deviceId))
  let idx = 1
  while (used.has(`${prefix}-${String(idx).padStart(2, '0')}`)) {
    idx++
  }
  return `${prefix}-${String(idx).padStart(2, '0')}`
}

/** 创建可通过全部校验的标准仓库演示布局模板 */
export function createStarterLayout(options?: StarterLayoutOptions): LayoutDraftModel {
  const warehouseName = options?.warehouseName?.trim() || '智能立库主仓'
  const rows = Math.max(2, Math.floor(options?.rows ?? 3))
  const columns = Math.max(3, Math.floor(options?.columns ?? 4))
  const layers = Math.max(1, Math.floor(options?.layers ?? 2))

  const cells: LayoutCellModel[] = []
  const chargingStations: LayoutChargingStationModel[] = []
  const buffers: LayoutBufferModel[] = []

  const chargeCol = Math.max(2, columns - 1)
  const bufferCol = Math.max(2, columns - 1)

  for (let layer = 1; layer <= layers; layer++) {
    for (let row = 1; row <= rows; row++) {
      for (let col = 1; col <= columns; col++) {
        let kind: GridCellKind = 'Location'

        if (row === 1) {
          if (col === 1 || col === columns) {
            kind = 'HoistAccess'
          } else if (col === chargeCol) {
            kind = 'ChargingStation'
          } else {
            kind = 'Aisle'
          }
        } else if (rows >= 3 && row === rows) {
          kind = col === bufferCol ? 'Buffer' : 'Aisle'
        } else if (rows === 2 && row === 2 && col === bufferCol) {
          kind = 'Buffer'
        }

        const connectivity = clampConnectivityToBounds(ALL_GRID_DIRS, row, col, rows, columns)
        cells.push({ layer, row, column: col, kind, connectivity })

        if (kind === 'ChargingStation') {
          chargingStations.push({ code: `CHG-L${layer}`, layer, row, column: col })
        } else if (kind === 'Buffer') {
          buffers.push({
            code: `BUF-L${layer}-R${row}-C${col}`,
            layer,
            row,
            column: col,
            capacity: 1,
          })
        }
      }
    }
  }

  const devices: LayoutDeviceModel[] = [
    {
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      port: 5101,
      row: Math.min(2, rows),
      column: 1,
      layer: 1,
      initialBattery: 85,
    },
    {
      deviceId: 'SHUTTLE-02',
      kind: 'Shuttle',
      port: 5102,
      row: Math.min(2, rows),
      column: columns,
      layer: 1,
      initialBattery: 85,
    },
    {
      deviceId: 'CONVEYOR-01',
      kind: 'Conveyor',
      port: 5201,
      row: 1,
      column: 1,
      layer: 1,
      initialBattery: null,
    },
    {
      deviceId: 'LIFT-01',
      kind: 'Lift',
      port: 5301,
      row: 1,
      column: 1,
      layer: 1,
      initialBattery: null,
    },
    {
      deviceId: 'LIFT-02',
      kind: 'Lift',
      port: 5302,
      row: 1,
      column: columns,
      layer: 1,
      initialBattery: null,
    },
  ]

  return {
    warehouseName,
    rows,
    columns,
    layers,
    cells,
    devices,
    chargingStations,
    buffers,
  }
}

/** 调整仓库排/列/层尺寸，裁剪越界联通并补齐新增层特殊格 */
export function resizeLayoutDraft(
  draft: LayoutDraftModel,
  nextRows: number,
  nextCols: number,
  nextLayers: number,
): LayoutDraftModel {
  const rows = Math.max(1, Math.floor(nextRows))
  const columns = Math.max(1, Math.floor(nextCols))
  const layers = Math.max(1, Math.floor(nextLayers))

  const oldMap = new Map<string, LayoutCellModel>()
  for (const c of draft.cells) {
    oldMap.set(cellKey(c.layer, c.row, c.column), c)
  }

  const keptDevices = draft.devices
    .filter((d) => d.row <= rows && d.column <= columns && d.layer <= layers)
    .map((d) => ({ ...d }))

  const liftCoordSet = new Set(
    keptDevices.filter((d) => d.kind === 'Lift').map((d) => `${d.row}:${d.column}`),
  )

  const newCells: LayoutCellModel[] = []
  for (let layer = 1; layer <= layers; layer++) {
    for (let row = 1; row <= rows; row++) {
      for (let col = 1; col <= columns; col++) {
        const existing = oldMap.get(cellKey(layer, row, col))
        const isLiftShaft = liftCoordSet.has(`${row}:${col}`)
        let kind: GridCellKind = existing ? existing.kind : 'Location'
        if (isLiftShaft) {
          kind = 'HoistAccess'
        } else if (kind === 'HoistAccess') {
          kind = 'Aisle'
        }

        const rawConn = existing ? existing.connectivity : ALL_GRID_DIRS
        const connectivity = clampConnectivityToBounds(rawConn, row, col, rows, columns)
        newCells.push({ layer, row, column: col, kind, connectivity })
      }
    }
  }

  // 对新增格与相邻已有格做对称联通修补
  const newMap = new Map<string, LayoutCellModel>()
  for (const c of newCells) newMap.set(cellKey(c.layer, c.row, c.column), c)

  for (const c of newCells) {
    const east = newMap.get(cellKey(c.layer, c.row, c.column + 1))
    if (east) {
      const hasE = (c.connectivity & GRID_DIR.East) !== 0
      const hasW = (east.connectivity & GRID_DIR.West) !== 0
      if (hasE !== hasW) {
        c.connectivity |= GRID_DIR.East
        east.connectivity |= GRID_DIR.West
      }
    }
    const south = newMap.get(cellKey(c.layer, c.row + 1, c.column))
    if (south) {
      const hasS = (c.connectivity & GRID_DIR.South) !== 0
      const hasN = (south.connectivity & GRID_DIR.North) !== 0
      if (hasS !== hasN) {
        c.connectivity |= GRID_DIR.South
        south.connectivity |= GRID_DIR.North
      }
    }
  }

  // 确保每层恰好 1 个充电桩
  for (let layer = 1; layer <= layers; layer++) {
    const layerCells = newCells.filter((c) => c.layer === layer)
    const stations = layerCells.filter((c) => c.kind === 'ChargingStation')
    if (stations.length === 0) {
      const candidate =
        layerCells.find((c) => c.kind === 'Aisle') ??
        layerCells.find((c) => c.kind !== 'HoistAccess') ??
        layerCells[0]
      if (candidate) {
        candidate.kind = 'ChargingStation'
      }
    } else if (stations.length > 1) {
      for (let i = 1; i < stations.length; i++) {
        stations[i].kind = 'Aisle'
      }
    }
  }

  const oldStationByKey = new Map(
    draft.chargingStations.map((s) => [cellKey(s.layer, s.row, s.column), s]),
  )
  const oldBufferByKey = new Map(draft.buffers.map((b) => [cellKey(b.layer, b.row, b.column), b]))

  const chargingStations: LayoutChargingStationModel[] = newCells
    .filter((c) => c.kind === 'ChargingStation')
    .map((c) => {
      const old = oldStationByKey.get(cellKey(c.layer, c.row, c.column))
      return old ? { ...old } : { code: `CHG-L${c.layer}`, layer: c.layer, row: c.row, column: c.column }
    })

  const buffers: LayoutBufferModel[] = newCells
    .filter((c) => c.kind === 'Buffer')
    .map((c) => {
      const old = oldBufferByKey.get(cellKey(c.layer, c.row, c.column))
      return old
        ? { ...old }
        : {
            code: `BUF-L${c.layer}-R${c.row}-C${c.column}`,
            layer: c.layer,
            row: c.row,
            column: c.column,
            capacity: 1,
          }
    })

  return {
    warehouseName: draft.warehouseName,
    rows,
    columns,
    layers,
    cells: newCells,
    devices: keptDevices,
    chargingStations,
    buffers,
  }
}
