import { toLayoutDraftDto } from '@/api/layouts'
import type {
  DeviceKind,
  GridCellKind,
  LayoutBufferModel,
  LayoutCellModel,
  LayoutChargingStationModel,
  LayoutDeviceModel,
  LayoutDraftDto,
  LayoutDraftModel,
} from '@/types/layout'
import { clampConnectivityToBounds, GRID_DIR } from '@/utils/connectivityCodec'
import { toBeijingIsoString } from '@/utils/formatters'

/** 布局导出文件格式标识 */
export const LAYOUT_EXPORT_FORMAT = 'wcs-demo-layout' as const

/** 布局导出文件 Schema 版本 */
export const LAYOUT_EXPORT_SCHEMA_VERSION = 1 as const

/** 仓库布局导出文件信封（v1） */
export interface LayoutExportFileV1 {
  format: typeof LAYOUT_EXPORT_FORMAT
  schemaVersion: typeof LAYOUT_EXPORT_SCHEMA_VERSION
  exportedAt: string
  sourceVersion: number | null
  layout: LayoutDraftDto
}

/** 支持识别的导入来源格式 */
export type ImportedLayoutSourceFormat = 'envelope-v1' | 'draft' | 'api-response' | 'simulator'

/** 导入解析结果 */
export type ParseImportedLayoutResult =
  | { ok: true; draft: LayoutDraftModel; sourceFormat: ImportedLayoutSourceFormat }
  | { ok: false; error: string }

const MAX_ROWS = 50
const MAX_COLUMNS = 50
const MAX_LAYERS = 20
const MAX_TOTAL_CELLS = 10000

const VALID_CELL_KINDS: ReadonlySet<string> = new Set<GridCellKind>([
  'Location',
  'Aisle',
  'ChargingStation',
  'Buffer',
  'HoistAccess',
  'Conveyor',
])

const VALID_DEVICE_KINDS: ReadonlySet<string> = new Set<DeviceKind>(['Shuttle', 'Conveyor', 'Lift'])

const DIRECTION_TOKEN_MAP: ReadonlyMap<string, number> = new Map<string, number>([
  ['north', GRID_DIR.North],
  ['east', GRID_DIR.East],
  ['south', GRID_DIR.South],
  ['west', GRID_DIR.West],
])

type ParseStepResult<T> = { ok: true; value: T } | { ok: false; error: string }

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function isPositiveInteger(value: unknown): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value >= 1
}

function isValidCellKind(value: unknown): value is GridCellKind {
  return typeof value === 'string' && VALID_CELL_KINDS.has(value)
}

function isValidDeviceKind(value: unknown): value is DeviceKind {
  return typeof value === 'string' && VALID_DEVICE_KINDS.has(value)
}

function parseStrictConnectivity(raw: unknown, label: string): ParseStepResult<number> {
  if (typeof raw === 'number') {
    if (!Number.isInteger(raw) || raw < 0 || raw > 15) {
      return { ok: false, error: `${label} 联通方向数值非法：${raw}（仅允许 0–15 整数）` }
    }
    return { ok: true, value: raw }
  }

  if (typeof raw === 'string') {
    const trimmed = raw.trim()
    if (!trimmed) {
      return { ok: false, error: `${label} 联通方向不能为空字符串` }
    }
    if (trimmed.toLowerCase() === 'none') {
      return { ok: true, value: GRID_DIR.None }
    }
    let mask = 0
    for (const part of trimmed.split(',')) {
      const token = part.trim()
      const flag = DIRECTION_TOKEN_MAP.get(token.toLowerCase())
      if (flag === undefined) {
        return { ok: false, error: `${label} 包含非法联通方向：${token || '(空)'}` }
      }
      mask |= flag
    }
    return { ok: true, value: mask }
  }

  if (Array.isArray(raw)) {
    if (raw.length === 0) {
      return { ok: true, value: GRID_DIR.None }
    }
    let mask = 0
    for (const item of raw) {
      if (typeof item !== 'string') {
        return { ok: false, error: `${label} 联通方向数组元素必须为字符串` }
      }
      const token = item.trim()
      if (token.toLowerCase() === 'none' && raw.length === 1) {
        return { ok: true, value: GRID_DIR.None }
      }
      const flag = DIRECTION_TOKEN_MAP.get(token.toLowerCase())
      if (flag === undefined) {
        return { ok: false, error: `${label} 包含非法联通方向：${token || '(空)'}` }
      }
      mask |= flag
    }
    return { ok: true, value: mask }
  }

  return { ok: false, error: `${label} 缺少有效的联通方向定义` }
}

function validateDimensions(
  rows: unknown,
  columns: unknown,
  layers: unknown,
): ParseStepResult<{ rows: number; columns: number; layers: number }> {
  if (!isPositiveInteger(rows) || rows > MAX_ROWS) {
    return { ok: false, error: `排数（rows）必须为 1–${MAX_ROWS} 之间的整数` }
  }
  if (!isPositiveInteger(columns) || columns > MAX_COLUMNS) {
    return { ok: false, error: `列数（columns）必须为 1–${MAX_COLUMNS} 之间的整数` }
  }
  if (!isPositiveInteger(layers) || layers > MAX_LAYERS) {
    return { ok: false, error: `层数（layers）必须为 1–${MAX_LAYERS} 之间的整数` }
  }
  const total = rows * columns * layers
  if (total > MAX_TOTAL_CELLS) {
    return {
      ok: false,
      error: `网格总格数（${total}）超过上限 ${MAX_TOTAL_CELLS}，请缩小仓库尺寸`,
    }
  }
  return { ok: true, value: { rows, columns, layers } }
}

function parseDevices(
  rawDevices: unknown,
  allowDeviceTypeAlias: boolean,
): ParseStepResult<LayoutDeviceModel[]> {
  if (rawDevices === undefined) {
    return { ok: true, value: [] }
  }
  if (!Array.isArray(rawDevices)) {
    return { ok: false, error: 'devices 字段必须为数组' }
  }

  const devices: LayoutDeviceModel[] = []
  for (let i = 0; i < rawDevices.length; i++) {
    const item = rawDevices[i]
    const label = `设备[${i}]`
    if (!isRecord(item)) {
      return { ok: false, error: `${label} 必须为对象` }
    }
    if (typeof item.deviceId !== 'string') {
      return { ok: false, error: `${label} 缺少有效的 deviceId 字符串` }
    }
    const rawKind = allowDeviceTypeAlias ? (item.deviceType ?? item.kind) : item.kind
    if (!isValidDeviceKind(rawKind)) {
      return { ok: false, error: `${label} 设备类型非法：${String(rawKind)}` }
    }
    if (!isPositiveInteger(item.port) || item.port > 65535) {
      return { ok: false, error: `${label} 端口必须为 1–65535 的整数` }
    }
    if (!isPositiveInteger(item.row) || !isPositiveInteger(item.column) || !isPositiveInteger(item.layer)) {
      return { ok: false, error: `${label} 坐标（layer/row/column）必须为正整数` }
    }

    let initialBattery: number | null = null
    if (item.initialBattery !== undefined && item.initialBattery !== null) {
      if (typeof item.initialBattery !== 'number' || !Number.isFinite(item.initialBattery)) {
        return { ok: false, error: `${label} initialBattery 必须为有限数字或 null` }
      }
      initialBattery = item.initialBattery
    }

    devices.push({
      deviceId: item.deviceId,
      kind: rawKind,
      port: item.port,
      row: item.row,
      column: item.column,
      layer: item.layer,
      initialBattery,
    })
  }

  return { ok: true, value: devices }
}

function parseChargingStations(raw: unknown): ParseStepResult<LayoutChargingStationModel[]> {
  if (raw === undefined) {
    return { ok: true, value: [] }
  }
  if (!Array.isArray(raw)) {
    return { ok: false, error: 'chargingStations 字段必须为数组' }
  }

  const stations: LayoutChargingStationModel[] = []
  for (let i = 0; i < raw.length; i++) {
    const item = raw[i]
    const label = `充电桩[${i}]`
    if (!isRecord(item)) {
      return { ok: false, error: `${label} 必须为对象` }
    }
    if (typeof item.code !== 'string') {
      return { ok: false, error: `${label} 缺少有效的 code 字符串` }
    }
    if (!isPositiveInteger(item.layer) || !isPositiveInteger(item.row) || !isPositiveInteger(item.column)) {
      return { ok: false, error: `${label} 坐标（layer/row/column）必须为正整数` }
    }
    stations.push({
      code: item.code,
      layer: item.layer,
      row: item.row,
      column: item.column,
    })
  }

  return { ok: true, value: stations }
}

function parseBuffers(raw: unknown): ParseStepResult<LayoutBufferModel[]> {
  if (raw === undefined) {
    return { ok: true, value: [] }
  }
  if (!Array.isArray(raw)) {
    return { ok: false, error: 'buffers 字段必须为数组' }
  }

  const buffers: LayoutBufferModel[] = []
  for (let i = 0; i < raw.length; i++) {
    const item = raw[i]
    const label = `缓冲位[${i}]`
    if (!isRecord(item)) {
      return { ok: false, error: `${label} 必须为对象` }
    }
    if (typeof item.code !== 'string') {
      return { ok: false, error: `${label} 缺少有效的 code 字符串` }
    }
    if (!isPositiveInteger(item.layer) || !isPositiveInteger(item.row) || !isPositiveInteger(item.column)) {
      return { ok: false, error: `${label} 坐标（layer/row/column）必须为正整数` }
    }
    if (!isPositiveInteger(item.capacity)) {
      return { ok: false, error: `${label} capacity 必须为正整数` }
    }
    buffers.push({
      code: item.code,
      layer: item.layer,
      row: item.row,
      column: item.column,
      capacity: item.capacity,
    })
  }

  return { ok: true, value: buffers }
}

/** 当未显式提供 chargingStations / buffers 清单时，依据特殊网格自动补全默认编码与容量 */
function autoCompleteSpecialMetadata(
  cells: LayoutCellModel[],
  stations: LayoutChargingStationModel[],
  buffers: LayoutBufferModel[],
): { chargingStations: LayoutChargingStationModel[]; buffers: LayoutBufferModel[] } {
  const finalStations =
    stations.length > 0
      ? stations
      : cells
          .filter((c) => c.kind === 'ChargingStation')
          .map((c) => ({
            code: `CHG-L${c.layer}-R${c.row}-C${c.column}`,
            layer: c.layer,
            row: c.row,
            column: c.column,
          }))

  const finalBuffers =
    buffers.length > 0
      ? buffers
      : cells
          .filter((c) => c.kind === 'Buffer')
          .map((c) => ({
            code: `BUF-L${c.layer}-R${c.row}-C${c.column}`,
            layer: c.layer,
            row: c.row,
            column: c.column,
            capacity: 1,
          }))

  return { chargingStations: finalStations, buffers: finalBuffers }
}

function resolveWarehouseName(rawName: unknown, fallbackWarehouseName?: string): ParseStepResult<string> {
  if (rawName !== undefined && rawName !== null) {
    if (typeof rawName !== 'string') {
      return { ok: false, error: 'warehouseName 必须为字符串' }
    }
    if (rawName.trim().length > 0) {
      return { ok: true, value: rawName }
    }
  }
  const fallback = fallbackWarehouseName?.trim()
  return { ok: true, value: fallback && fallback.length > 0 ? fallback : '导入仓库' }
}

function parseDraftPayload(
  obj: Record<string, unknown>,
  sourceFormat: 'envelope-v1' | 'draft' | 'api-response',
  fallbackWarehouseName?: string,
): ParseImportedLayoutResult {
  const nameRes = resolveWarehouseName(obj.warehouseName, fallbackWarehouseName)
  if (!nameRes.ok) return nameRes

  const dimsRes = validateDimensions(obj.rows, obj.columns, obj.layers)
  if (!dimsRes.ok) return dimsRes

  if (!Array.isArray(obj.cells)) {
    return { ok: false, error: 'cells 字段必须为数组' }
  }

  const cells: LayoutCellModel[] = []
  for (let i = 0; i < obj.cells.length; i++) {
    const item = obj.cells[i]
    const label = `网格[${i}]`
    if (!isRecord(item)) {
      return { ok: false, error: `${label} 必须为对象` }
    }
    if (!isPositiveInteger(item.layer) || !isPositiveInteger(item.row) || !isPositiveInteger(item.column)) {
      return { ok: false, error: `${label} 坐标（layer/row/column）必须为正整数` }
    }
    if (!isValidCellKind(item.kind)) {
      return { ok: false, error: `${label} 网格类型非法：${String(item.kind)}` }
    }
    const connRes = parseStrictConnectivity(item.connectivity, label)
    if (!connRes.ok) return connRes

    cells.push({
      layer: item.layer,
      row: item.row,
      column: item.column,
      kind: item.kind,
      connectivity: connRes.value,
    })
  }

  const devicesRes = parseDevices(obj.devices, false)
  if (!devicesRes.ok) return devicesRes

  const stationsRes = parseChargingStations(obj.chargingStations)
  if (!stationsRes.ok) return stationsRes

  const buffersRes = parseBuffers(obj.buffers)
  if (!buffersRes.ok) return buffersRes

  const { chargingStations, buffers } = autoCompleteSpecialMetadata(
    cells,
    stationsRes.value,
    buffersRes.value,
  )

  return {
    ok: true,
    sourceFormat,
    draft: {
      warehouseName: nameRes.value,
      rows: dimsRes.value.rows,
      columns: dimsRes.value.columns,
      layers: dimsRes.value.layers,
      cells,
      devices: devicesRes.value,
      chargingStations,
      buffers,
    },
  }
}

/** 解析设备模拟器 `layout.json` 专属格式（`warehouse` + `grid` 稀疏覆盖，支持 `deviceType`/`type` 别名） */
function parseSimulatorPayload(
  root: Record<string, unknown>,
  fallbackWarehouseName?: string,
): ParseImportedLayoutResult {
  const warehouse = root.warehouse
  const grid = root.grid
  if (!isRecord(warehouse) || !isRecord(grid)) {
    return { ok: false, error: '模拟器布局文件缺少有效的 warehouse 或 grid 对象' }
  }

  const rawName = root.warehouseName ?? warehouse.warehouseName ?? warehouse.name
  const nameRes = resolveWarehouseName(rawName, fallbackWarehouseName)
  if (!nameRes.ok) return nameRes

  const dimsRes = validateDimensions(warehouse.rows, warehouse.columns, warehouse.layers)
  if (!dimsRes.ok) return dimsRes
  const { rows, columns, layers } = dimsRes.value

  const defaultKindRaw = grid.defaultType ?? 'Location'
  if (!isValidCellKind(defaultKindRaw)) {
    return { ok: false, error: `grid.defaultType 非法：${String(defaultKindRaw)}` }
  }

  let defaultConnectivity: number = GRID_DIR.East | GRID_DIR.West
  if (grid.defaultConnectivity !== undefined) {
    const defaultConnRes = parseStrictConnectivity(grid.defaultConnectivity, 'grid.defaultConnectivity')
    if (!defaultConnRes.ok) return defaultConnRes
    defaultConnectivity = defaultConnRes.value
  }

  // 先按 defaultType 与边界钳制后的 defaultConnectivity 铺底全部网格
  const cellMap = new Map<string, LayoutCellModel>()
  for (let l = 1; l <= layers; l++) {
    for (let r = 1; r <= rows; r++) {
      for (let c = 1; c <= columns; c++) {
        cellMap.set(`${l}:${r}:${c}`, {
          layer: l,
          row: r,
          column: c,
          kind: defaultKindRaw,
          connectivity: clampConnectivityToBounds(defaultConnectivity, r, c, rows, columns),
        })
      }
    }
  }

  const extraOutOfBoundsCells: LayoutCellModel[] = []
  if (grid.cells !== undefined) {
    if (!Array.isArray(grid.cells)) {
      return { ok: false, error: 'grid.cells 字段必须为数组' }
    }
    for (let i = 0; i < grid.cells.length; i++) {
      const item = grid.cells[i]
      const label = `grid.cells[${i}]`
      if (!isRecord(item)) {
        return { ok: false, error: `${label} 必须为对象` }
      }
      if (!isPositiveInteger(item.layer) || !isPositiveInteger(item.row) || !isPositiveInteger(item.column)) {
        return { ok: false, error: `${label} 坐标（layer/row/column）必须为正整数` }
      }
      const rawKind = item.type ?? item.kind
      if (!isValidCellKind(rawKind)) {
        return { ok: false, error: `${label} 网格类型非法：${String(rawKind)}` }
      }
      let connectivity: number
      if (item.connectivity !== undefined) {
        const connRes = parseStrictConnectivity(item.connectivity, label)
        if (!connRes.ok) return connRes
        connectivity = connRes.value
      } else {
        connectivity = clampConnectivityToBounds(defaultConnectivity, item.row, item.column, rows, columns)
      }

      const cell: LayoutCellModel = {
        layer: item.layer,
        row: item.row,
        column: item.column,
        kind: rawKind,
        connectivity,
      }
      const key = `${item.layer}:${item.row}:${item.column}`
      if (cellMap.has(key)) {
        cellMap.set(key, cell)
      } else {
        // 保留越界格而非静默丢弃，交由后续 layoutValidator 报告精确越界坐标错误
        extraOutOfBoundsCells.push(cell)
      }
    }
  }

  const cells = [...cellMap.values(), ...extraOutOfBoundsCells]

  const devicesRes = parseDevices(root.devices, true)
  if (!devicesRes.ok) return devicesRes

  const stationsRes = parseChargingStations(root.chargingStations)
  if (!stationsRes.ok) return stationsRes

  const buffersRes = parseBuffers(root.buffers)
  if (!buffersRes.ok) return buffersRes

  const { chargingStations, buffers } = autoCompleteSpecialMetadata(
    cells,
    stationsRes.value,
    buffersRes.value,
  )

  return {
    ok: true,
    sourceFormat: 'simulator',
    draft: {
      warehouseName: nameRes.value,
      rows,
      columns,
      layers,
      cells,
      devices: devicesRes.value,
      chargingStations,
      buffers,
    },
  }
}

/** 构造标准布局导出信封（v1） */
export function buildLayoutExportPayload(
  draft: LayoutDraftModel,
  sourceVersion?: number | null,
): LayoutExportFileV1 {
  return {
    format: LAYOUT_EXPORT_FORMAT,
    schemaVersion: LAYOUT_EXPORT_SCHEMA_VERSION,
    exportedAt: toBeijingIsoString(),
    sourceVersion: sourceVersion ?? null,
    layout: toLayoutDraftDto(draft),
  }
}

/** 生成安全的布局导出文件名（清理 Windows 非法字符并附加版本与时间戳） */
export function formatLayoutExportFileName(
  warehouseName: string,
  sourceVersion?: number | null,
  now: Date = new Date(),
): string {
  const sanitized = warehouseName
    .replace(/[\\/:*?"<>|]+/g, '-')
    .replace(/\s+/g, '-')
    .replace(/-+/g, '-')
    .replace(/^[-.]+|[-.]+$/g, '')

  const baseName = sanitized.length > 0 ? sanitized : 'warehouse-layout'
  const versionTag =
    sourceVersion !== null && sourceVersion !== undefined && Number.isInteger(sourceVersion)
      ? `v${sourceVersion}`
      : 'draft'

  const pad = (n: number) => String(n).padStart(2, '0')
  const timestamp = `${now.getFullYear()}${pad(now.getMonth() + 1)}${pad(now.getDate())}-${pad(now.getHours())}${pad(now.getMinutes())}${pad(now.getSeconds())}`

  return `${baseName}-${versionTag}-${timestamp}.json`
}

/** 解析并严格校验导入的布局 JSON（兼容信封 v1 / API 响应 / 模拟器配置 / 草稿 DTO） */
export function parseImportedLayoutJson(
  rawText: string,
  fallbackWarehouseName?: string,
): ParseImportedLayoutResult {
  let parsed: unknown
  try {
    parsed = JSON.parse(rawText)
  } catch {
    return { ok: false, error: 'JSON 格式非法，请检查文件内容后重试' }
  }

  if (!isRecord(parsed)) {
    return { ok: false, error: '导入文件根节点必须为 JSON 对象' }
  }

  // 1. 标准导出信封 v1
  if ('format' in parsed || 'schemaVersion' in parsed) {
    if (parsed.format !== LAYOUT_EXPORT_FORMAT) {
      return {
        ok: false,
        error: `不支持的布局导出格式：${String(parsed.format)}（期望 ${LAYOUT_EXPORT_FORMAT}）`,
      }
    }
    if (parsed.schemaVersion !== LAYOUT_EXPORT_SCHEMA_VERSION) {
      return {
        ok: false,
        error: `不支持的布局导出版本：${String(parsed.schemaVersion)}（当前仅支持 v${LAYOUT_EXPORT_SCHEMA_VERSION}）`,
      }
    }
    if (!isRecord(parsed.layout)) {
      return { ok: false, error: '布局导出信封缺少有效的 layout 对象' }
    }
    return parseDraftPayload(parsed.layout, 'envelope-v1', fallbackWarehouseName)
  }

  // 2. ApiResponse<PublishedLayoutDto> 包装体
  if (parsed.success === true && isRecord(parsed.data)) {
    return parseDraftPayload(parsed.data, 'api-response', fallbackWarehouseName)
  }

  // 3. 设备模拟器 layout.json 格式
  if (isRecord(parsed.warehouse) && isRecord(parsed.grid) && !('rows' in parsed)) {
    return parseSimulatorPayload(parsed, fallbackWarehouseName)
  }

  // 4. 顶层 LayoutDraftDto / PublishedLayoutDto
  return parseDraftPayload(parsed, 'draft', fallbackWarehouseName)
}
