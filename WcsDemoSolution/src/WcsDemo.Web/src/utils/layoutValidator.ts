import type { LayoutCellModel, LayoutDraftModel } from '@/types/layout'
import { ALL_GRID_DIRS, DIRECTION_LIST, GRID_DIR } from './connectivityCodec'

/** 布局校验问题项 */
export interface LayoutValidationIssue {
  code: string
  message: string
  layer?: number
  row?: number
  column?: number
  deviceId?: string
}

/** 生成网格唯一索引键 */
export function cellKey(layer: number, row: number, column: number): string {
  return `${layer}:${row}:${column}`
}

/** 判断指定坐标是否位于网格边界（第 1 排 / 末排 / 第 1 列 / 末列） */
export function isBoundaryCell(rows: number, columns: number, row: number, column: number): boolean {
  return row === 1 || row === rows || column === 1 || column === columns
}

function validateBasicAndCells(
  draft: LayoutDraftModel,
  issues: LayoutValidationIssue[],
): Map<string, LayoutCellModel> | null {
  const name = draft.warehouseName.trim()
  if (!name) {
    issues.push({ code: 'WAREHOUSE_NAME_EMPTY', message: '仓库名称不能为空' })
  } else if (name.length > 64) {
    issues.push({ code: 'WAREHOUSE_NAME_TOO_LONG', message: '仓库名称长度不能超过 64' })
  }

  if (draft.rows < 1 || draft.columns < 1 || draft.layers < 1) {
    issues.push({ code: 'WAREHOUSE_DIMENSIONS_INVALID', message: '仓库排/列/层必须大于 0' })
    return null
  }

  const cellMap = new Map<string, LayoutCellModel>()
  for (const cell of draft.cells) {
    if ((cell.connectivity & ~ALL_GRID_DIRS) !== 0) {
      issues.push({
        code: 'CONNECTIVITY_INVALID',
        message: `网格联通方向非法：L${cell.layer}-R${cell.row}-C${cell.column}`,
        layer: cell.layer,
        row: cell.row,
        column: cell.column,
      })
    }
    if (
      cell.layer < 1 ||
      cell.layer > draft.layers ||
      cell.row < 1 ||
      cell.row > draft.rows ||
      cell.column < 1 ||
      cell.column > draft.columns
    ) {
      issues.push({
        code: 'CELL_OUT_OF_BOUNDS',
        message: `网格坐标越界：L${cell.layer}-R${cell.row}-C${cell.column}`,
        layer: cell.layer,
        row: cell.row,
        column: cell.column,
      })
      continue
    }
    const key = cellKey(cell.layer, cell.row, cell.column)
    if (cellMap.has(key)) {
      issues.push({
        code: 'CELL_DUPLICATE',
        message: `网格坐标重复：L${cell.layer}-R${cell.row}-C${cell.column}`,
        layer: cell.layer,
        row: cell.row,
        column: cell.column,
      })
      continue
    }
    cellMap.set(key, cell)
  }

  const expectedCount = draft.rows * draft.columns * draft.layers
  if (cellMap.size !== expectedCount) {
    issues.push({
      code: 'CELL_INCOMPLETE',
      message: `网格数量必须完整覆盖全部单元格（期望 ${expectedCount}，实际 ${cellMap.size}）`,
    })
  }

  return cellMap
}

function validateConnectivitySymmetry(
  draft: LayoutDraftModel,
  cellMap: Map<string, LayoutCellModel>,
  issues: LayoutValidationIssue[],
): void {
  for (const cell of cellMap.values()) {
    for (const dir of DIRECTION_LIST) {
      if ((cell.connectivity & dir.flag) === 0) continue
      const nRow = cell.row + dir.dRow
      const nCol = cell.column + dir.dCol
      if (nRow < 1 || nRow > draft.rows || nCol < 1 || nCol > draft.columns) {
        issues.push({
          code: 'CONNECTIVITY_OUT_OF_BOUNDS',
          message: `联通指向越界：L${cell.layer}-R${cell.row}-C${cell.column} 的 ${dir.label}`,
          layer: cell.layer,
          row: cell.row,
          column: cell.column,
        })
        continue
      }
      const neighbor = cellMap.get(cellKey(cell.layer, nRow, nCol))
      if (!neighbor || (neighbor.connectivity & dir.opposite) === 0) {
        issues.push({
          code: 'CONNECTIVITY_ASYMMETRIC',
          message: `联通不对称：L${cell.layer}-R${cell.row}-C${cell.column} 的 ${dir.label} 未与邻格双向互通`,
          layer: cell.layer,
          row: cell.row,
          column: cell.column,
        })
      }
    }
  }
}

function validateStationsAndBuffers(
  draft: LayoutDraftModel,
  cellMap: Map<string, LayoutCellModel>,
  issues: LayoutValidationIssue[],
): void {
  for (let layer = 1; layer <= draft.layers; layer++) {
    let stationCount = 0
    for (const cell of cellMap.values()) {
      if (cell.layer === layer && cell.kind === 'ChargingStation') {
        stationCount++
      }
    }
    if (stationCount < 1) {
      issues.push({
        code: 'CHARGING_STATION_COUNT',
        message: `第 ${layer} 层至少需要 1 个充电桩，当前 0 个`,
        layer,
      })
    }
  }

  const stationCells: LayoutCellModel[] = []
  const bufferCells: LayoutCellModel[] = []
  for (const cell of cellMap.values()) {
    if (cell.kind === 'ChargingStation') stationCells.push(cell)
    if (cell.kind === 'Buffer') bufferCells.push(cell)

    if (cell.kind === 'Conveyor') {
      if (cell.layer !== 1) {
        issues.push({
          code: 'CONVEYOR_LAYER_INVALID',
          message: `输送线格必须位于第 1 层：L${cell.layer}-R${cell.row}-C${cell.column}`,
          layer: cell.layer,
          row: cell.row,
          column: cell.column,
        })
      }
      if (!isBoundaryCell(draft.rows, draft.columns, cell.row, cell.column)) {
        issues.push({
          code: 'CONVEYOR_NOT_ON_BOUNDARY',
          message: `输送线格必须位于第 1 层网格边界：L${cell.layer}-R${cell.row}-C${cell.column}`,
          layer: cell.layer,
          row: cell.row,
          column: cell.column,
        })
      }
    }

    if (
      (cell.kind === 'ChargingStation' ||
        cell.kind === 'Buffer' ||
        cell.kind === 'HoistAccess' ||
        cell.kind === 'Conveyor') &&
      cell.connectivity === GRID_DIR.None
    ) {
      issues.push({
        code: 'SPECIAL_CELL_DISCONNECTED',
        message: `特殊格必须至少有一个联通方向：L${cell.layer}-R${cell.row}-C${cell.column}`,
        layer: cell.layer,
        row: cell.row,
        column: cell.column,
      })
    }
  }

  if (draft.chargingStations.length > 0) {
    const codes = new Set<string>()
    const coords = new Set<string>()
    for (const st of draft.chargingStations) {
      const code = st.code.trim()
      if (!code || code.length > 32) {
        issues.push({
          code: 'STATION_CODE_INVALID',
          message: `充电桩编号非法（需 1–32 字符）：L${st.layer}-R${st.row}-C${st.column}`,
          layer: st.layer,
          row: st.row,
          column: st.column,
        })
      } else if (codes.has(code)) {
        issues.push({
          code: 'STATION_CODE_DUPLICATE',
          message: `充电桩编号重复：${code}`,
          layer: st.layer,
          row: st.row,
          column: st.column,
        })
      } else {
        codes.add(code)
      }

      const key = cellKey(st.layer, st.row, st.column)
      const cell = cellMap.get(key)
      if (!cell || cell.kind !== 'ChargingStation' || coords.has(key)) {
        issues.push({
          code: 'STATION_COORD_MISMATCH',
          message: `充电桩 ${code || '(空)'} 坐标 L${st.layer}-R${st.row}-C${st.column} 与网格不一致`,
          layer: st.layer,
          row: st.row,
          column: st.column,
        })
      } else {
        coords.add(key)
      }
    }
    if (draft.chargingStations.length !== stationCells.length) {
      issues.push({
        code: 'STATION_COUNT_MISMATCH',
        message: `充电桩清单数量（${draft.chargingStations.length}）与网格桩位数量（${stationCells.length}）不一致`,
      })
    }
  }

  if (draft.buffers.length > 0) {
    const codes = new Set<string>()
    const coords = new Set<string>()
    for (const buf of draft.buffers) {
      const code = buf.code.trim()
      if (!code || code.length > 32) {
        issues.push({
          code: 'BUFFER_CODE_INVALID',
          message: `缓冲位编号非法（需 1–32 字符）：L${buf.layer}-R${buf.row}-C${buf.column}`,
          layer: buf.layer,
          row: buf.row,
          column: buf.column,
        })
      } else if (codes.has(code)) {
        issues.push({
          code: 'BUFFER_CODE_DUPLICATE',
          message: `缓冲位编号重复：${code}`,
          layer: buf.layer,
          row: buf.row,
          column: buf.column,
        })
      } else {
        codes.add(code)
      }

      if (!Number.isInteger(buf.capacity) || buf.capacity < 1) {
        issues.push({
          code: 'BUFFER_CAPACITY_INVALID',
          message: `缓冲位 ${code || '(空)'} 容量必须为大于 0 的整数`,
          layer: buf.layer,
          row: buf.row,
          column: buf.column,
        })
      }

      const key = cellKey(buf.layer, buf.row, buf.column)
      const cell = cellMap.get(key)
      if (!cell || cell.kind !== 'Buffer' || coords.has(key)) {
        issues.push({
          code: 'BUFFER_COORD_MISMATCH',
          message: `缓冲位 ${code || '(空)'} 坐标 L${buf.layer}-R${buf.row}-C${buf.column} 与网格不一致`,
          layer: buf.layer,
          row: buf.row,
          column: buf.column,
        })
      } else {
        coords.add(key)
      }
    }
    if (draft.buffers.length !== bufferCells.length) {
      issues.push({
        code: 'BUFFER_COUNT_MISMATCH',
        message: `缓冲位清单数量（${draft.buffers.length}）与网格缓冲格数量（${bufferCells.length}）不一致`,
      })
    }
  }
}

function validateDevicesAndHoists(
  draft: LayoutDraftModel,
  cellMap: Map<string, LayoutCellModel>,
  issues: LayoutValidationIssue[],
): { liftCoords: Set<string>; hasConveyors: boolean } {
  if (draft.devices.length === 0) {
    issues.push({ code: 'DEVICES_EMPTY', message: '布局未包含任何设备' })
  }

  const deviceIds = new Set<string>()
  const usedPorts = new Set<number>()
  const liftCoords = new Set<string>()
  const conveyorCoords = new Set<string>()
  let hasConveyors = false

  for (const device of draft.devices) {
    const id = device.deviceId.trim()
    if (!id || id.length > 32) {
      issues.push({
        code: 'DEVICE_ID_INVALID',
        message: '设备编号不能为空且长度不超过 32',
        deviceId: device.deviceId,
      })
    } else if (deviceIds.has(id)) {
      issues.push({
        code: 'DEVICE_ID_DUPLICATE',
        message: `设备编号重复：${id}`,
        deviceId: id,
      })
    } else {
      deviceIds.add(id)
    }

    if (!Number.isInteger(device.port) || device.port < 1 || device.port > 65535) {
      issues.push({
        code: 'DEVICE_PORT_INVALID',
        message: `设备 ${id} 端口非法（1–65535）：${device.port}`,
        deviceId: id,
      })
    } else if (usedPorts.has(device.port)) {
      issues.push({
        code: 'DEVICE_PORT_DUPLICATE',
        message: `端口 ${device.port} 被多台设备占用`,
        deviceId: id,
      })
    } else {
      usedPorts.add(device.port)
    }

    const inBounds =
      device.layer >= 1 &&
      device.layer <= draft.layers &&
      device.row >= 1 &&
      device.row <= draft.rows &&
      device.column >= 1 &&
      device.column <= draft.columns

    if (!inBounds) {
      issues.push({
        code: 'DEVICE_OUT_OF_BOUNDS',
        message: `设备 ${id} 坐标越界：L${device.layer}-R${device.row}-C${device.column}`,
        layer: device.layer,
        row: device.row,
        column: device.column,
        deviceId: id,
      })
    }

    if (
      device.initialBattery !== null &&
      (!Number.isFinite(device.initialBattery) || device.initialBattery < 0 || device.initialBattery > 100)
    ) {
      issues.push({
        code: 'DEVICE_BATTERY_INVALID',
        message: `设备 ${id} 初始电量必须在 0–100 之间`,
        deviceId: id,
      })
    }

    if (device.kind === 'Lift') {
      const rcKey = `${device.row}:${device.column}`
      if (liftCoords.has(rcKey)) {
        issues.push({
          code: 'LIFT_COORD_DUPLICATE',
          message: `提升机 ${id} 与其他提升机占用同一井道坐标 R${device.row}-C${device.column}`,
          row: device.row,
          column: device.column,
          deviceId: id,
        })
      } else {
        liftCoords.add(rcKey)
      }

      for (let layer = 1; layer <= draft.layers; layer++) {
        const c = cellMap.get(cellKey(layer, device.row, device.column))
        if (!c || c.kind !== 'HoistAccess') {
          issues.push({
            code: 'LIFT_MISSING_HOIST_ACCESS',
            message: `提升机 ${id} 在 L${layer}-R${device.row}-C${device.column} 缺少井道口格`,
            layer,
            row: device.row,
            column: device.column,
            deviceId: id,
          })
        }
      }
    }

    if (device.kind === 'Conveyor') {
      hasConveyors = true
      if (device.layer !== 1) {
        issues.push({
          code: 'CONVEYOR_LAYER_INVALID',
          message: `输送线设备 ${id} 必须位于第 1 层：L${device.layer}-R${device.row}-C${device.column}`,
          layer: device.layer,
          row: device.row,
          column: device.column,
          deviceId: id,
        })
      }
      if (inBounds && !isBoundaryCell(draft.rows, draft.columns, device.row, device.column)) {
        issues.push({
          code: 'CONVEYOR_NOT_ON_BOUNDARY',
          message: `输送线设备 ${id} 必须位于第 1 层网格边界：L${device.layer}-R${device.row}-C${device.column}`,
          layer: device.layer,
          row: device.row,
          column: device.column,
          deviceId: id,
        })
      }

      const convKey = cellKey(device.layer, device.row, device.column)
      if (conveyorCoords.has(convKey)) {
        issues.push({
          code: 'CONVEYOR_COORD_DUPLICATE',
          message: `输送线设备 ${id} 与其他输送线占用同一坐标 L${device.layer}-R${device.row}-C${device.column}`,
          layer: device.layer,
          row: device.row,
          column: device.column,
          deviceId: id,
        })
      } else {
        conveyorCoords.add(convKey)
      }

      const cell = cellMap.get(convKey)
      if (!cell || cell.kind !== 'Conveyor') {
        issues.push({
          code: 'CONVEYOR_MISSING_CELL',
          message: `输送线设备 ${id} 所在格 L${device.layer}-R${device.row}-C${device.column} 必须为输送线格`,
          layer: device.layer,
          row: device.row,
          column: device.column,
          deviceId: id,
        })
      }
    }
  }

  // 反向校验：每个 HoistAccess / Conveyor 格必须归属对应设备，且每个 HoistAccess 至少联通 1 个非 HoistAccess 邻格
  for (const cell of cellMap.values()) {
    if (cell.kind === 'HoistAccess') {
      if (!liftCoords.has(`${cell.row}:${cell.column}`)) {
        issues.push({
          code: 'HOIST_ACCESS_ORPHAN',
          message: `井道口格 L${cell.layer}-R${cell.row}-C${cell.column} 无对应提升机`,
          layer: cell.layer,
          row: cell.row,
          column: cell.column,
        })
      }

      const hasNonHoistNeighbor = DIRECTION_LIST.some((dir) => {
        if ((cell.connectivity & dir.flag) === 0) return false
        const neighbor = cellMap.get(cellKey(cell.layer, cell.row + dir.dRow, cell.column + dir.dCol))
        return neighbor !== undefined && neighbor.kind !== 'HoistAccess'
      })
      if (!hasNonHoistNeighbor) {
        issues.push({
          code: 'HOIST_ACCESS_NO_NON_HOIST_NEIGHBOR',
          message: `井道口格 L${cell.layer}-R${cell.row}-C${cell.column} 必须至少联通 1 个非井道口邻格`,
          layer: cell.layer,
          row: cell.row,
          column: cell.column,
        })
      }
    }
    if (
      cell.kind === 'Conveyor' &&
      !conveyorCoords.has(cellKey(cell.layer, cell.row, cell.column))
    ) {
      issues.push({
        code: 'CONVEYOR_CELL_ORPHAN',
        message: `输送线格 L${cell.layer}-R${cell.row}-C${cell.column} 无对应输送线设备`,
        layer: cell.layer,
        row: cell.row,
        column: cell.column,
      })
    }
  }

  return { liftCoords, hasConveyors }
}

/** 校验空车拓扑可达性：存在输送线时从第 1 层输送线跨层 BFS；仅存在提升机时分楼层从井道口 BFS */
function validateReachability(
  draft: LayoutDraftModel,
  cellMap: Map<string, LayoutCellModel>,
  liftCoords: Set<string>,
  hasConveyors: boolean,
  issues: LayoutValidationIssue[],
): void {
  if (!hasConveyors && liftCoords.size === 0) return

  if (hasConveyors) {
    const starts: LayoutCellModel[] = []
    const locations: LayoutCellModel[] = []
    for (const cell of cellMap.values()) {
      if (cell.layer === 1 && cell.kind === 'Conveyor') starts.push(cell)
      if (cell.kind === 'Location') locations.push(cell)
    }

    const visited = new Set<string>()
    const queue: Array<{ cell: LayoutCellModel; canExitHorizontally: boolean }> = []
    for (const s of starts) {
      const key = cellKey(s.layer, s.row, s.column)
      if (!visited.has(key)) {
        visited.add(key)
        queue.push({ cell: s, canExitHorizontally: true })
      }
    }

    while (queue.length > 0) {
      const { cell: cur, canExitHorizontally } = queue.shift()!
      const curIsHoist = cur.kind === 'HoistAccess'

      if (canExitHorizontally) {
        for (const dir of DIRECTION_LIST) {
          if ((cur.connectivity & dir.flag) === 0) continue
          const nKey = cellKey(cur.layer, cur.row + dir.dRow, cur.column + dir.dCol)
          if (visited.has(nKey)) continue
          const next = cellMap.get(nKey)
          if (!next) continue
          const nextIsHoist = next.kind === 'HoistAccess'
          // 禁止水平方向从井道口直接跨越到另一井道口，井道口仅作为同层出入口与跨层换乘节点
          if (curIsHoist && nextIsHoist) continue
          visited.add(nKey)
          // 进入同层另一井道口后仅允许垂直换层，不允许借道水平穿出（防止同层假通路）
          queue.push({ cell: next, canExitHorizontally: !nextIsHoist })
        }
      }

      // 经 HoistAccess 跨层跳转（落到目标层后允许走出至目标层非 HoistAccess 邻格）
      if (curIsHoist) {
        for (let targetLayer = 1; targetLayer <= draft.layers; targetLayer++) {
          if (targetLayer === cur.layer) continue
          const liftKey = cellKey(targetLayer, cur.row, cur.column)
          if (visited.has(liftKey)) continue
          const liftCell = cellMap.get(liftKey)
          if (liftCell && liftCell.kind === 'HoistAccess') {
            visited.add(liftKey)
            queue.push({ cell: liftCell, canExitHorizontally: true })
          }
        }
      }
    }

    for (const loc of locations) {
      if (!visited.has(cellKey(loc.layer, loc.row, loc.column))) {
        issues.push({
          code: 'LOCATION_UNREACHABLE',
          message: `库位不可达：L${loc.layer}-R${loc.row}-C${loc.column} 无法从第 1 层输送线空车到达`,
          layer: loc.layer,
          row: loc.row,
          column: loc.column,
        })
      }
    }
    return
  }

  for (let layer = 1; layer <= draft.layers; layer++) {
    const starts: LayoutCellModel[] = []
    const locations: LayoutCellModel[] = []
    for (const cell of cellMap.values()) {
      if (cell.layer !== layer) continue
      if (cell.kind === 'HoistAccess') starts.push(cell)
      if (cell.kind === 'Location') locations.push(cell)
    }

    const visited = new Set<string>()
    const queue: LayoutCellModel[] = []
    for (const s of starts) {
      const key = cellKey(s.layer, s.row, s.column)
      if (!visited.has(key)) {
        visited.add(key)
        queue.push(s)
      }
    }

    while (queue.length > 0) {
      const cur = queue.shift()!
      for (const dir of DIRECTION_LIST) {
        if ((cur.connectivity & dir.flag) === 0) continue
        const nKey = cellKey(cur.layer, cur.row + dir.dRow, cur.column + dir.dCol)
        if (visited.has(nKey)) continue
        const next = cellMap.get(nKey)
        // 同层可达性禁止借道其他 HoistAccess 格
        if (next && next.kind !== 'HoistAccess') {
          visited.add(nKey)
          queue.push(next)
        }
      }
    }

    for (const loc of locations) {
      if (!visited.has(cellKey(loc.layer, loc.row, loc.column))) {
        issues.push({
          code: 'LOCATION_UNREACHABLE',
          message: `库位不可达：L${loc.layer}-R${loc.row}-C${loc.column} 无法从本层提升机井道口空车到达`,
          layer: loc.layer,
          row: loc.row,
          column: loc.column,
        })
      }
    }
  }
}

/** 校验仓库布局草稿的尺寸、拓扑联通性、特殊格清单、设备端口与空车可达性 */
export function validateLayoutDraft(draft: LayoutDraftModel): LayoutValidationIssue[] {
  const issues: LayoutValidationIssue[] = []
  const cellMap = validateBasicAndCells(draft, issues)
  if (!cellMap) return issues

  validateConnectivitySymmetry(draft, cellMap, issues)
  validateStationsAndBuffers(draft, cellMap, issues)
  const { liftCoords, hasConveyors } = validateDevicesAndHoists(draft, cellMap, issues)
  validateReachability(draft, cellMap, liftCoords, hasConveyors, issues)

  return issues
}
