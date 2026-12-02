import { describe, it, expect, vi, beforeEach } from 'vitest'
import { setActivePinia, createPinia } from 'pinia'
import { useLayoutStore } from '@/stores/layout'
import { GRID_DIR } from '@/utils/connectivityCodec'
import { createStarterLayout } from '@/utils/layoutTemplates'
import * as layoutsApi from '@/api/layouts'
import { ApiError } from '@/types/api'

vi.mock('@/api/layouts', () => ({
  getCurrentLayoutApi: vi.fn(),
  listLayoutVersionsApi: vi.fn(),
  getLayoutVersionApi: vi.fn(),
  publishLayoutApi: vi.fn(),
  rollbackLayoutApi: vi.fn(),
}))

describe('useLayoutStore 建模器状态与操作', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
  })

  it('后端尚未发布布局（404）时自动降级初始化标准模板并标记未发布引导', async () => {
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockRejectedValue(new ApiError(404, '仓库尚未发布有效布局'))
    vi.mocked(layoutsApi.listLayoutVersionsApi).mockResolvedValue([])

    const store = useLayoutStore()
    await store.loadCurrentLayout()

    expect(store.isEmptyServerLayout).toBe(true)
    expect(store.draft.cells.length).toBeGreaterThan(0)
    expect(store.validationIssues).toEqual([])
  })

  it('支持切换相邻格双向联通与撤销/重做', () => {
    const store = useLayoutStore()
    store.initFromTemplate()

    const c1 = store.getCell(1, 2, 1)!
    const c2 = store.getCell(1, 2, 2)!
    expect(c2).toBeDefined()
    const beforeHasEast = (c1.connectivity & GRID_DIR.East) !== 0

    store.toggleEdgeConnectivity(1, 2, 1, GRID_DIR.East)
    expect((store.getCell(1, 2, 1)!.connectivity & GRID_DIR.East) !== 0).toBe(!beforeHasEast)
    expect((store.getCell(1, 2, 2)!.connectivity & GRID_DIR.West) !== 0).toBe(!beforeHasEast)
    expect(store.canUndo).toBe(true)

    store.undo()
    expect((store.getCell(1, 2, 1)!.connectivity & GRID_DIR.East) !== 0).toBe(beforeHasEast)
    expect(store.canRedo).toBe(true)

    store.redo()
    expect((store.getCell(1, 2, 1)!.connectivity & GRID_DIR.East) !== 0).toBe(!beforeHasEast)
  })

  it('新增与移动提升机时自动跨全部层同步 HoistAccess 井道口格', () => {
    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2 })

    const lift = store.addDevice('Lift', 1, 3, 2)
    expect(lift.port).toBe(5303)
    expect(store.getCell(1, 3, 2)?.kind).toBe('HoistAccess')
    expect(store.getCell(2, 3, 2)?.kind).toBe('HoistAccess')

    store.moveDevice(lift.deviceId, 1, 3, 4)
    expect(store.getCell(1, 3, 2)?.kind).toBe('Aisle')
    expect(store.getCell(2, 3, 2)?.kind).toBe('Aisle')
    expect(store.getCell(1, 3, 4)?.kind).toBe('HoistAccess')
    expect(store.getCell(2, 3, 4)?.kind).toBe('HoistAccess')
    expect(store.validationIssues).toEqual([])
  })

  it('支持矩形填充、擦除、同层复制到其他层以及发布与回滚重置历史栈', async () => {
    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2 })

    store.batchFillRect(1, 2, 1, 2, 3, 'Aisle')
    expect(store.getCell(1, 2, 2)?.kind).toBe('Aisle')

    store.eraseCell(1, 2, 2)
    expect(store.getCell(1, 2, 2)?.kind).toBe('Location')

    store.copyLayerToOthers(1)
    expect(store.getCell(2, 2, 1)?.kind).toBe('Aisle')

    const publishedModel = {
      ...store.draft,
      warehouseId: 1,
      currentVersionNumber: 3,
      publishedAt: '2026-11-30T10:00:00Z',
    }
    vi.mocked(layoutsApi.publishLayoutApi).mockResolvedValue(publishedModel)
    vi.mocked(layoutsApi.listLayoutVersionsApi).mockResolvedValue([
      { id: 3, versionNumber: 3, publishedAt: '2026-11-30T10:00:00Z' },
    ])

    await store.publishCurrentDraft()
    expect(store.currentPublishedVersion).toBe(3)
    expect(store.dirty).toBe(false)
    expect(store.canUndo).toBe(false)
    expect(store.canRedo).toBe(false)

    vi.mocked(layoutsApi.rollbackLayoutApi).mockResolvedValue({
      ...publishedModel,
      currentVersionNumber: 4,
    })
    await store.rollbackToVersion(2)
    expect(store.currentPublishedVersion).toBe(4)
    expect(store.dirty).toBe(false)
  })

  it('撤销缩减层数或移除设备时自动裁剪 activeLayer 并清理越界选中态，重做可恢复', () => {
    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2 })

    store.resizeWarehouse(3, 4, 3)
    store.activeLayer = 3
    store.selectCell({ layer: 3, row: 1, column: 1 })
    expect(store.selectedCell).toEqual({ layer: 3, row: 1, column: 1 })

    store.undo()
    expect(store.draft.layers).toBe(2)
    expect(store.activeLayer).toBe(2)
    expect(store.activeLayerCells.length).toBeGreaterThan(0)
    expect(store.selectedCell).toBeNull()

    store.redo()
    expect(store.draft.layers).toBe(3)
    expect(store.activeLayer).toBe(2)
    expect(store.activeLayerCells.length).toBeGreaterThan(0)

    const added = store.addDevice('Shuttle', 3, 2, 2)
    expect(store.selectedDeviceId).toBe(added.deviceId)
    store.undo()
    expect(store.selectedDeviceId).toBeNull()
  })

  it('loadCurrentLayout 命中 404 回退模板时同步清空已有选中态', async () => {
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockRejectedValue(new ApiError(404, '仓库尚未发布有效布局'))

    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2 })
    store.selectCell({ layer: 2, row: 1, column: 1 })
    expect(store.selectedCell).not.toBeNull()

    await store.loadCurrentLayout()
    expect(store.selectedCell).toBeNull()
    expect(store.selectedDeviceId).toBeNull()
    expect(store.activeLayer).toBe(1)
  })

  it('paintCell 拒绝在非第 1 层绘制 Conveyor，且切换非第 1 层时 paint-conveyor 工具自动切回 select', () => {
    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2 })

    store.paintCell(2, 3, 1, 'Conveyor')
    expect(store.getCell(2, 3, 1)?.kind).not.toBe('Conveyor')

    store.activeTool = 'paint-conveyor'
    store.activeLayer = 2
    expect(store.activeTool).toBe('select')
  })

  it('新增、移动、更新与删除 Conveyor 设备强制第 1 层并双向联动 Conveyor/Aisle 格', () => {
    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2 })

    // 即使传入 layer = 2，也强制落在 layer = 1 并自动设置对应格为 Conveyor
    const conv2 = store.addDevice('Conveyor', 2, 3, 4)
    expect(conv2.layer).toBe(1)
    expect(store.getCell(1, 3, 4)?.kind).toBe('Conveyor')
    expect(store.validationIssues).toEqual([])

    // 移动至 (1, 3, 2)：旧格复原 Aisle，新格置为 Conveyor，且 layer 强制为 1
    store.moveDevice(conv2.deviceId, 2, 3, 2)
    expect(store.draft.devices.find((d) => d.deviceId === conv2.deviceId)?.layer).toBe(1)
    expect(store.getCell(1, 3, 4)?.kind).toBe('Aisle')
    expect(store.getCell(1, 3, 2)?.kind).toBe('Conveyor')
    expect(store.validationIssues).toEqual([])

    // updateDevice 尝试改到第 2 层并变更坐标：强制保持第 1 层并联动网格
    store.updateDevice(conv2.deviceId, { layer: 2, row: 1, column: 2 })
    expect(store.draft.devices.find((d) => d.deviceId === conv2.deviceId)?.layer).toBe(1)
    expect(store.getCell(1, 3, 2)?.kind).toBe('Aisle')
    expect(store.getCell(1, 1, 2)?.kind).toBe('Conveyor')
    expect(store.validationIssues).toEqual([])

    // 删除设备后对应格复原为 Aisle
    store.removeDevice(conv2.deviceId)
    expect(store.getCell(1, 1, 2)?.kind).toBe('Aisle')
    expect(store.validationIssues).toEqual([])
  })

  it('同层涂刷多个充电桩生成坐标编码 CHG-L{layer}-R{row}-C{col} 且 copyLayerToOthers 不向非 1 层复制 Conveyor 格', () => {
    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2 })

    store.paintCell(1, 1, 2, 'ChargingStation')
    const addedStation = store.draft.chargingStations.find(
      (s) => s.layer === 1 && s.row === 1 && s.column === 2,
    )
    expect(addedStation?.code).toBe('CHG-L1-R1-C2')
    expect(store.validationIssues).toEqual([])

    store.copyLayerToOthers(1)
    expect(store.getCell(2, 3, 1)?.kind).toBe('Aisle')
    expect(store.validationIssues).toEqual([])
  })

  it('importDraft 替换草稿、重置视图选中态、标记 dirty，并支持完整撤销与重做', () => {
    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2, warehouseName: '导入前仓库' })
    store.activeLayer = 2
    store.selectCell({ layer: 2, row: 1, column: 2 })
    store.dirty = false

    const imported = createStarterLayout({ rows: 4, columns: 5, layers: 3, warehouseName: '导入后仓库' })
    store.importDraft(imported)

    expect(store.draft.warehouseName).toBe('导入后仓库')
    expect(store.draft.rows).toBe(4)
    expect(store.draft.columns).toBe(5)
    expect(store.draft.layers).toBe(3)
    expect(store.activeLayer).toBe(1)
    expect(store.selectedCell).toBeNull()
    expect(store.selectedDeviceId).toBeNull()
    expect(store.dirty).toBe(true)
    expect(store.canUndo).toBe(true)

    store.undo()
    expect(store.draft.warehouseName).toBe('导入前仓库')
    expect(store.draft.rows).toBe(3)
    expect(store.draft.columns).toBe(4)
    expect(store.draft.layers).toBe(2)
    expect(store.canRedo).toBe(true)

    store.redo()
    expect(store.draft.warehouseName).toBe('导入后仓库')
    expect(store.draft.rows).toBe(4)
    expect(store.draft.columns).toBe(5)
    expect(store.draft.layers).toBe(3)
  })
})
