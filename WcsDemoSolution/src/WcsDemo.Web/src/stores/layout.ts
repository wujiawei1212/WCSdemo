import { computed, ref, watch } from 'vue'
import { defineStore } from 'pinia'
import {
  getCurrentLayoutApi,
  getLayoutVersionApi,
  listLayoutVersionsApi,
  publishLayoutApi,
  rollbackLayoutApi,
} from '@/api/layouts'
import { ApiError } from '@/types/api'
import type {
  DeviceKind,
  GridCellKind,
  LayoutBufferModel,
  LayoutCellModel,
  LayoutChargingStationModel,
  LayoutDeviceModel,
  LayoutDraftModel,
  LayoutVersionSummary,
} from '@/types/layout'
import {
  ALL_GRID_DIRS,
  clampConnectivityToBounds,
  defaultConnectivityForKind,
  directionDelta,
  DIRECTION_LIST,
  oppositeDirection,
} from '@/utils/connectivityCodec'
import { cellKey, validateLayoutDraft, type LayoutValidationIssue } from '@/utils/layoutValidator'
import {
  createStarterLayout,
  nextAvailablePort,
  nextDeviceId,
  resizeLayoutDraft,
  type StarterLayoutOptions,
} from '@/utils/layoutTemplates'

export type { LayoutValidationIssue, StarterLayoutOptions }

/** 建模器画布工具类型 */
export type EditorTool =
  | 'select'
  | 'pan'
  | 'paint-location'
  | 'paint-aisle'
  | 'paint-charging'
  | 'paint-buffer'
  | 'paint-hoist'
  | 'paint-conveyor'
  | 'fill-rect'
  | 'eraser'
  | 'connect'

/** 画布选中网格坐标 */
export interface SelectedCellCoord {
  layer: number
  row: number
  column: number
}

const MAX_HISTORY = 50

function cloneDraft(draft: LayoutDraftModel): LayoutDraftModel {
  return {
    warehouseName: draft.warehouseName,
    rows: draft.rows,
    columns: draft.columns,
    layers: draft.layers,
    cells: draft.cells.map((c) => ({ ...c })),
    devices: draft.devices.map((d) => ({ ...d })),
    chargingStations: draft.chargingStations.map((s) => ({ ...s })),
    buffers: draft.buffers.map((b) => ({ ...b })),
  }
}

/** 仓库布局建模器 Pinia 状态存储（含撤销/重做与发布/回滚） */
export const useLayoutStore = defineStore('layout', () => {
  const draft = ref<LayoutDraftModel>(createStarterLayout())
  const activeLayer = ref(1)
  const activeTool = ref<EditorTool>('select')
  const fillCellKind = ref<GridCellKind>('Location')
  const autoSyncSymmetry = ref(true)
  const selectedCell = ref<SelectedCellCoord | null>(null)
  const selectedDeviceId = ref<string | null>(null)

  const loading = ref(false)
  const publishing = ref(false)
  const dirty = ref(false)
  const isEmptyServerLayout = ref(false)
  const currentPublishedVersion = ref<number | null>(null)
  const publishedAt = ref<string | null>(null)
  const versions = ref<LayoutVersionSummary[]>([])

  const undoStack = ref<LayoutDraftModel[]>([])
  const redoStack = ref<LayoutDraftModel[]>([])

  // 切换至非第 1 层时，若当前工具为输送线格画笔则自动切回选择工具
  watch(
    activeLayer,
    (layer) => {
      if (layer !== 1 && activeTool.value === 'paint-conveyor') {
        activeTool.value = 'select'
      }
    },
    { flush: 'sync' },
  )

  const cellIndex = computed(() => {
    const map = new Map<string, LayoutCellModel>()
    for (const c of draft.value.cells) {
      map.set(cellKey(c.layer, c.row, c.column), c)
    }
    return map
  })

  const activeLayerCells = computed(() =>
    draft.value.cells.filter((c) => c.layer === activeLayer.value),
  )

  const activeLayerDevices = computed(() =>
    draft.value.devices.filter((d) => d.kind === 'Lift' || d.layer === activeLayer.value),
  )

  const validationIssues = computed<LayoutValidationIssue[]>(() => validateLayoutDraft(draft.value))

  const invalidCellKeys = computed(() => {
    const set = new Set<string>()
    for (const issue of validationIssues.value) {
      if (issue.layer && issue.row && issue.column) {
        set.add(cellKey(issue.layer, issue.row, issue.column))
      }
    }
    return set
  })

  const canUndo = computed(() => undoStack.value.length > 0)
  const canRedo = computed(() => redoStack.value.length > 0)

  const selectedCellModel = computed<LayoutCellModel | null>(() => {
    if (!selectedCell.value) return null
    return (
      cellIndex.value.get(
        cellKey(selectedCell.value.layer, selectedCell.value.row, selectedCell.value.column),
      ) ?? null
    )
  })

  const selectedDeviceModel = computed<LayoutDeviceModel | null>(() => {
    if (!selectedDeviceId.value) return null
    return draft.value.devices.find((d) => d.deviceId === selectedDeviceId.value) ?? null
  })

  function getCell(layer: number, row: number, column: number): LayoutCellModel | undefined {
    return cellIndex.value.get(cellKey(layer, row, column))
  }

  function pushHistory(): void {
    undoStack.value.push(cloneDraft(draft.value))
    if (undoStack.value.length > MAX_HISTORY) {
      undoStack.value.shift()
    }
    redoStack.value = []
    dirty.value = true
  }

  function resetHistory(): void {
    undoStack.value = []
    redoStack.value = []
  }

  function syncSpecialMetadata(): void {
    const oldStations = new Map(
      draft.value.chargingStations.map((s) => [cellKey(s.layer, s.row, s.column), s]),
    )
    const oldBuffers = new Map(
      draft.value.buffers.map((b) => [cellKey(b.layer, b.row, b.column), b]),
    )

    const nextStations: LayoutChargingStationModel[] = []
    const nextBuffers: LayoutBufferModel[] = []

    for (const c of draft.value.cells) {
      const k = cellKey(c.layer, c.row, c.column)
      if (c.kind === 'ChargingStation') {
        const existing = oldStations.get(k)
        nextStations.push(
          existing
            ? { ...existing }
            : { code: `CHG-L${c.layer}-R${c.row}-C${c.column}`, layer: c.layer, row: c.row, column: c.column },
        )
      } else if (c.kind === 'Buffer') {
        const existing = oldBuffers.get(k)
        nextBuffers.push(
          existing
            ? { ...existing }
            : {
                code: `BUF-L${c.layer}-R${c.row}-C${c.column}`,
                layer: c.layer,
                row: c.row,
                column: c.column,
                capacity: 1,
              },
        )
      }
    }

    draft.value.chargingStations = nextStations
    draft.value.buffers = nextBuffers
  }

  function syncNeighborsForCell(cell: LayoutCellModel): void {
    if (!autoSyncSymmetry.value) return
    for (const dir of DIRECTION_LIST) {
      const neighbor = getCell(cell.layer, cell.row + dir.dRow, cell.column + dir.dCol)
      if (!neighbor) continue
      const enabled = (cell.connectivity & dir.flag) !== 0
      if (enabled) {
        neighbor.connectivity |= dir.opposite
      } else {
        neighbor.connectivity &= ~dir.opposite
      }
    }
  }

  function applyCellKindInternal(cell: LayoutCellModel, kind: GridCellKind, resetConnectivity = true): void {
    cell.kind = kind
    if (resetConnectivity) {
      cell.connectivity = defaultConnectivityForKind(
        kind,
        cell.row,
        cell.column,
        draft.value.rows,
        draft.value.columns,
      )
      syncNeighborsForCell(cell)
    }
  }

  function selectCell(coord: SelectedCellCoord | null): void {
    selectedCell.value = coord
    if (coord) {
      selectedDeviceId.value = null
      activeLayer.value = coord.layer
    }
  }

  function selectDevice(deviceId: string | null): void {
    selectedDeviceId.value = deviceId
    if (deviceId) {
      selectedCell.value = null
      const dev = draft.value.devices.find((d) => d.deviceId === deviceId)
      if (dev && dev.kind !== 'Lift') {
        activeLayer.value = dev.layer
      }
    }
  }

  function setWarehouseName(name: string): void {
    pushHistory()
    draft.value.warehouseName = name
  }

  function initFromTemplate(options?: StarterLayoutOptions): void {
    pushHistory()
    draft.value = createStarterLayout(options)
    activeLayer.value = 1
    selectedCell.value = null
    selectedDeviceId.value = null
  }

  function importDraft(nextDraft: LayoutDraftModel): void {
    pushHistory()
    draft.value = cloneDraft(nextDraft)
    activeLayer.value = 1
    selectedCell.value = null
    selectedDeviceId.value = null
  }

  function resizeWarehouse(rows: number, columns: number, layers: number): void {
    pushHistory()
    draft.value = resizeLayoutDraft(draft.value, rows, columns, layers)
    activeLayer.value = Math.min(activeLayer.value, draft.value.layers)
    selectedCell.value = null
    selectedDeviceId.value = null
  }

  function paintCell(layer: number, row: number, column: number, kind: GridCellKind): void {
    // 输送线格仅允许绘制在第 1 层
    if (kind === 'Conveyor' && layer !== 1) return
    const cell = draft.value.cells.find(
      (c) => c.layer === layer && c.row === row && c.column === column,
    )
    if (!cell || cell.kind === kind) return
    pushHistory()
    applyCellKindInternal(cell, kind, true)
    syncSpecialMetadata()
  }

  function batchFillRect(
    layer: number,
    r1: number,
    c1: number,
    r2: number,
    c2: number,
    kind: GridCellKind,
  ): void {
    if (kind === 'Conveyor' && layer !== 1) return
    const minR = Math.max(1, Math.min(r1, r2))
    const maxR = Math.min(draft.value.rows, Math.max(r1, r2))
    const minC = Math.max(1, Math.min(c1, c2))
    const maxC = Math.min(draft.value.columns, Math.max(c1, c2))

    pushHistory()
    for (let r = minR; r <= maxR; r++) {
      for (let c = minC; c <= maxC; c++) {
        const cell = getCell(layer, r, c)
        if (cell) {
          applyCellKindInternal(cell, kind, true)
        }
      }
    }
    syncSpecialMetadata()
  }

  function eraseCell(layer: number, row: number, column: number): void {
    const cell = draft.value.cells.find(
      (c) => c.layer === layer && c.row === row && c.column === column,
    )
    if (!cell) return
    pushHistory()
    cell.kind = 'Location'
    cell.connectivity = defaultConnectivityForKind(
      'Location',
      row,
      column,
      draft.value.rows,
      draft.value.columns,
    )
    syncNeighborsForCell(cell)
    syncSpecialMetadata()
  }

  function toggleEdgeConnectivity(layer: number, row: number, column: number, dirFlag: number): void {
    const cell = draft.value.cells.find(
      (c) => c.layer === layer && c.row === row && c.column === column,
    )
    if (!cell) return
    const { dRow, dCol } = directionDelta(dirFlag)
    const nRow = row + dRow
    const nCol = column + dCol
    const neighbor = draft.value.cells.find(
      (c) => c.layer === layer && c.row === nRow && c.column === nCol,
    )
    if (!neighbor) return

    pushHistory()
    const enabled = (cell.connectivity & dirFlag) !== 0
    if (enabled) {
      cell.connectivity &= ~dirFlag
      if (autoSyncSymmetry.value) {
        neighbor.connectivity &= ~oppositeDirection(dirFlag)
      }
    } else {
      cell.connectivity |= dirFlag
      if (autoSyncSymmetry.value) {
        neighbor.connectivity |= oppositeDirection(dirFlag)
      }
    }
  }

  function setCellConnectivity(layer: number, row: number, column: number, nextMask: number): void {
    const cell = draft.value.cells.find(
      (c) => c.layer === layer && c.row === row && c.column === column,
    )
    if (!cell) return
    pushHistory()
    cell.connectivity = clampConnectivityToBounds(
      nextMask,
      row,
      column,
      draft.value.rows,
      draft.value.columns,
    )
    syncNeighborsForCell(cell)
  }

  function updateStationMeta(layer: number, row: number, column: number, code: string): void {
    const station = draft.value.chargingStations.find(
      (s) => s.layer === layer && s.row === row && s.column === column,
    )
    if (!station) return
    pushHistory()
    station.code = code
  }

  function updateBufferMeta(
    layer: number,
    row: number,
    column: number,
    patch: Partial<Pick<LayoutBufferModel, 'code' | 'capacity'>>,
  ): void {
    const buf = draft.value.buffers.find(
      (b) => b.layer === layer && b.row === row && b.column === column,
    )
    if (!buf) return
    pushHistory()
    if (patch.code !== undefined) buf.code = patch.code
    if (patch.capacity !== undefined) buf.capacity = patch.capacity
  }

  function setLiftShaftCells(row: number, column: number, kind: 'HoistAccess' | 'Aisle'): void {
    for (let layer = 1; layer <= draft.value.layers; layer++) {
      const cell = draft.value.cells.find(
        (c) => c.layer === layer && c.row === row && c.column === column,
      )
      if (!cell) continue
      cell.kind = kind
      if (kind === 'HoistAccess' && cell.connectivity === 0) {
        cell.connectivity = clampConnectivityToBounds(
          ALL_GRID_DIRS,
          row,
          column,
          draft.value.rows,
          draft.value.columns,
        )
        syncNeighborsForCell(cell)
      }
    }
    syncSpecialMetadata()
  }

  function syncLiftShaftOnMove(
    excludeDeviceId: string,
    oldRow: number,
    oldCol: number,
    newRow: number,
    newCol: number,
  ): void {
    const otherLiftAtOld = draft.value.devices.some(
      (d) =>
        d.kind === 'Lift' &&
        d.deviceId !== excludeDeviceId &&
        d.row === oldRow &&
        d.column === oldCol,
    )
    if (!otherLiftAtOld) {
      setLiftShaftCells(oldRow, oldCol, 'Aisle')
    }
    setLiftShaftCells(newRow, newCol, 'HoistAccess')
  }

  function setConveyorCell(row: number, column: number, kind: 'Conveyor' | 'Aisle'): void {
    const cell = draft.value.cells.find(
      (c) => c.layer === 1 && c.row === row && c.column === column,
    )
    if (!cell) return
    cell.kind = kind
    if (kind === 'Conveyor' && cell.connectivity === 0) {
      cell.connectivity = clampConnectivityToBounds(
        ALL_GRID_DIRS,
        row,
        column,
        draft.value.rows,
        draft.value.columns,
      )
      syncNeighborsForCell(cell)
    }
    syncSpecialMetadata()
  }

  function syncConveyorCellOnMove(
    excludeDeviceId: string,
    oldRow: number,
    oldCol: number,
    newRow: number,
    newCol: number,
  ): void {
    const otherConveyorAtOld = draft.value.devices.some(
      (d) =>
        d.kind === 'Conveyor' &&
        d.deviceId !== excludeDeviceId &&
        d.layer === 1 &&
        d.row === oldRow &&
        d.column === oldCol,
    )
    if (!otherConveyorAtOld) {
      const oldCell = draft.value.cells.find(
        (c) => c.layer === 1 && c.row === oldRow && c.column === oldCol,
      )
      if (oldCell && oldCell.kind === 'Conveyor') {
        setConveyorCell(oldRow, oldCol, 'Aisle')
      }
    }
    setConveyorCell(newRow, newCol, 'Conveyor')
  }

  function addDevice(kind: DeviceKind, layer?: number, row?: number, column?: number): LayoutDeviceModel {
    pushHistory()
    const targetLayer = kind === 'Lift' || kind === 'Conveyor' ? 1 : (layer ?? activeLayer.value)
    const targetRow = Math.min(Math.max(1, row ?? 1), draft.value.rows)
    const targetCol = Math.min(Math.max(1, column ?? 1), draft.value.columns)

    const device: LayoutDeviceModel = {
      deviceId: nextDeviceId(draft.value.devices, kind),
      kind,
      port: nextAvailablePort(draft.value.devices, kind),
      row: targetRow,
      column: targetCol,
      layer: targetLayer,
      initialBattery: kind === 'Shuttle' ? 85 : null,
    }
    draft.value.devices.push(device)

    if (kind === 'Lift') {
      setLiftShaftCells(targetRow, targetCol, 'HoistAccess')
    } else if (kind === 'Conveyor') {
      setConveyorCell(targetRow, targetCol, 'Conveyor')
    }
    selectedDeviceId.value = device.deviceId
    selectedCell.value = null
    return device
  }

  function moveDevice(deviceId: string, layer: number, row: number, column: number): void {
    const device = draft.value.devices.find((d) => d.deviceId === deviceId)
    if (!device) return
    if (
      row < 1 ||
      row > draft.value.rows ||
      column < 1 ||
      column > draft.value.columns ||
      layer < 1 ||
      layer > draft.value.layers
    ) {
      return
    }
    if (
      device.row === row &&
      device.column === column &&
      (device.kind === 'Lift' || device.kind === 'Conveyor' || device.layer === layer)
    ) {
      return
    }

    pushHistory()
    const oldRow = device.row
    const oldCol = device.column
    device.row = row
    device.column = column
    if (device.kind === 'Lift') {
      syncLiftShaftOnMove(deviceId, oldRow, oldCol, row, column)
    } else if (device.kind === 'Conveyor') {
      device.layer = 1
      syncConveyorCellOnMove(deviceId, oldRow, oldCol, row, column)
    } else {
      device.layer = layer
    }
  }

  function updateDevice(
    deviceId: string,
    patch: Partial<Pick<LayoutDeviceModel, 'deviceId' | 'port' | 'row' | 'column' | 'layer' | 'initialBattery'>>,
  ): void {
    const device = draft.value.devices.find((d) => d.deviceId === deviceId)
    if (!device) return

    const oldRow = device.row
    const oldCol = device.column
    pushHistory()

    if (patch.deviceId !== undefined) device.deviceId = patch.deviceId
    if (patch.port !== undefined) device.port = patch.port
    if (patch.row !== undefined) device.row = patch.row
    if (patch.column !== undefined) device.column = patch.column
    if (device.kind === 'Conveyor') {
      device.layer = 1
    } else if (patch.layer !== undefined) {
      device.layer = patch.layer
    }
    if (patch.initialBattery !== undefined) device.initialBattery = patch.initialBattery

    if (device.kind === 'Lift' && (device.row !== oldRow || device.column !== oldCol)) {
      syncLiftShaftOnMove(device.deviceId, oldRow, oldCol, device.row, device.column)
    } else if (device.kind === 'Conveyor' && (device.row !== oldRow || device.column !== oldCol)) {
      syncConveyorCellOnMove(device.deviceId, oldRow, oldCol, device.row, device.column)
    }

    if (selectedDeviceId.value === deviceId && patch.deviceId) {
      selectedDeviceId.value = patch.deviceId
    }
  }

  function removeDevice(deviceId: string): void {
    const idx = draft.value.devices.findIndex((d) => d.deviceId === deviceId)
    if (idx < 0) return
    pushHistory()
    const [removed] = draft.value.devices.splice(idx, 1)
    if (removed.kind === 'Lift') {
      const otherLift = draft.value.devices.some(
        (d) => d.kind === 'Lift' && d.row === removed.row && d.column === removed.column,
      )
      if (!otherLift) {
        setLiftShaftCells(removed.row, removed.column, 'Aisle')
      }
    } else if (removed.kind === 'Conveyor') {
      const otherConveyor = draft.value.devices.some(
        (d) =>
          d.kind === 'Conveyor' &&
          d.layer === 1 &&
          d.row === removed.row &&
          d.column === removed.column,
      )
      if (!otherConveyor) {
        const cell = draft.value.cells.find(
          (c) => c.layer === 1 && c.row === removed.row && c.column === removed.column,
        )
        if (cell && cell.kind === 'Conveyor') {
          setConveyorCell(removed.row, removed.column, 'Aisle')
        }
      }
    }
    if (selectedDeviceId.value === deviceId) {
      selectedDeviceId.value = null
    }
  }

  function copyLayerToOthers(sourceLayer: number): void {
    const sourceCells = draft.value.cells.filter((c) => c.layer === sourceLayer)
    if (sourceCells.length === 0) return
    pushHistory()
    const layer1ConveyorCoords = new Set(
      draft.value.devices
        .filter((d) => d.kind === 'Conveyor' && d.layer === 1)
        .map((d) => `${d.row}:${d.column}`),
    )
    for (let layer = 1; layer <= draft.value.layers; layer++) {
      if (layer === sourceLayer) continue
      for (const src of sourceCells) {
        const target = getCell(layer, src.row, src.column)
        if (target) {
          if (layer !== 1 && src.kind === 'Conveyor') {
            target.kind = 'Aisle'
          } else if (layer === 1 && layer1ConveyorCoords.has(`${src.row}:${src.column}`)) {
            target.kind = 'Conveyor'
          } else {
            target.kind = src.kind
          }
          target.connectivity = src.connectivity
        }
      }
    }
    syncSpecialMetadata()
  }

  function sanitizeViewStateAfterRestore(): void {
    activeLayer.value = Math.max(1, Math.min(activeLayer.value, draft.value.layers))
    if (selectedCell.value) {
      const { layer, row, column } = selectedCell.value
      if (
        layer < 1 ||
        layer > draft.value.layers ||
        row < 1 ||
        row > draft.value.rows ||
        column < 1 ||
        column > draft.value.columns
      ) {
        selectedCell.value = null
      }
    }
    if (
      selectedDeviceId.value &&
      !draft.value.devices.some((d) => d.deviceId === selectedDeviceId.value)
    ) {
      selectedDeviceId.value = null
    }
  }

  function undo(): void {
    const prev = undoStack.value.pop()
    if (!prev) return
    redoStack.value.push(cloneDraft(draft.value))
    draft.value = prev
    sanitizeViewStateAfterRestore()
    dirty.value = true
  }

  function redo(): void {
    const next = redoStack.value.pop()
    if (!next) return
    undoStack.value.push(cloneDraft(draft.value))
    draft.value = next
    sanitizeViewStateAfterRestore()
    dirty.value = true
  }

  async function refreshVersions(): Promise<void> {
    versions.value = await listLayoutVersionsApi()
  }

  async function loadCurrentLayout(): Promise<void> {
    loading.value = true
    try {
      const current = await getCurrentLayoutApi()
      draft.value = cloneDraft(current)
      currentPublishedVersion.value = current.currentVersionNumber
      publishedAt.value = current.publishedAt
      isEmptyServerLayout.value = false
      activeLayer.value = 1
      selectedCell.value = null
      selectedDeviceId.value = null
      dirty.value = false
      resetHistory()
      await refreshVersions()
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) {
        draft.value = createStarterLayout()
        currentPublishedVersion.value = null
        publishedAt.value = null
        isEmptyServerLayout.value = true
        activeLayer.value = 1
        selectedCell.value = null
        selectedDeviceId.value = null
        dirty.value = false
        resetHistory()
        versions.value = []
      } else {
        throw err
      }
    } finally {
      loading.value = false
    }
  }

  async function loadVersion(versionNumber: number): Promise<void> {
    loading.value = true
    try {
      const target = await getLayoutVersionApi(versionNumber)
      pushHistory()
      draft.value = cloneDraft(target)
      activeLayer.value = 1
      selectedCell.value = null
      selectedDeviceId.value = null
    } finally {
      loading.value = false
    }
  }

  async function publishCurrentDraft(): Promise<void> {
    publishing.value = true
    try {
      const published = await publishLayoutApi(draft.value)
      draft.value = cloneDraft(published)
      currentPublishedVersion.value = published.currentVersionNumber
      publishedAt.value = published.publishedAt
      isEmptyServerLayout.value = false
      dirty.value = false
      resetHistory()
      await refreshVersions()
    } finally {
      publishing.value = false
    }
  }

  async function rollbackToVersion(versionNumber: number): Promise<void> {
    publishing.value = true
    try {
      const rolled = await rollbackLayoutApi(versionNumber)
      draft.value = cloneDraft(rolled)
      currentPublishedVersion.value = rolled.currentVersionNumber
      publishedAt.value = rolled.publishedAt
      isEmptyServerLayout.value = false
      dirty.value = false
      activeLayer.value = 1
      selectedCell.value = null
      selectedDeviceId.value = null
      resetHistory()
      await refreshVersions()
    } finally {
      publishing.value = false
    }
  }

  return {
    draft,
    activeLayer,
    activeTool,
    fillCellKind,
    autoSyncSymmetry,
    selectedCell,
    selectedDeviceId,
    loading,
    publishing,
    dirty,
    isEmptyServerLayout,
    currentPublishedVersion,
    publishedAt,
    versions,
    activeLayerCells,
    activeLayerDevices,
    validationIssues,
    invalidCellKeys,
    canUndo,
    canRedo,
    selectedCellModel,
    selectedDeviceModel,
    getCell,
    selectCell,
    selectDevice,
    setWarehouseName,
    initFromTemplate,
    importDraft,
    resizeWarehouse,
    paintCell,
    batchFillRect,
    eraseCell,
    toggleEdgeConnectivity,
    setCellConnectivity,
    updateStationMeta,
    updateBufferMeta,
    addDevice,
    moveDevice,
    updateDevice,
    removeDevice,
    copyLayerToOthers,
    undo,
    redo,
    refreshVersions,
    loadCurrentLayout,
    loadVersion,
    publishCurrentDraft,
    rollbackToVersion,
  }
})
