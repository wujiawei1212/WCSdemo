import { describe, it, expect } from 'vitest'
import { validateLayoutDraft } from '@/utils/layoutValidator'
import { createStarterLayout } from '@/utils/layoutTemplates'
import { GRID_DIR } from '@/utils/connectivityCodec'

describe('validateLayoutDraft 布局拓扑与设备校验', () => {
  it('标准演示模板通过全部 11 项校验无任何错误', () => {
    const draft = createStarterLayout()
    expect(validateLayoutDraft(draft)).toEqual([])
  })

  it('检测到单向不对称联通与越界联通', () => {
    const draft = createStarterLayout()
    const cell = draft.cells.find((c) => c.layer === 1 && c.row === 1 && c.column === 1)!
    cell.connectivity |= GRID_DIR.North // 指向网格外
    const neighbor = draft.cells.find((c) => c.layer === 1 && c.row === 1 && c.column === 2)!
    neighbor.connectivity &= ~GRID_DIR.West // 破坏与 (1,1) 的双向对称

    const issues = validateLayoutDraft(draft)
    expect(issues.some((i) => i.code === 'CONNECTIVITY_OUT_OF_BOUNDS')).toBe(true)
    expect(issues.some((i) => i.code === 'CONNECTIVITY_ASYMMETRIC')).toBe(true)
  })

  it('检测到缺少充电桩、提升机与井道口不匹配及不可达库位', () => {
    const draft = createStarterLayout()
    // 移除第 1 层充电桩
    const chg = draft.cells.find((c) => c.layer === 1 && c.kind === 'ChargingStation')!
    chg.kind = 'Aisle'
    draft.chargingStations = draft.chargingStations.filter((s) => s.layer !== 1)

    // 破坏第 2 层 (1,1) 井道口
    const hoistCell = draft.cells.find((c) => c.layer === 2 && c.row === 1 && c.column === 1)!
    hoistCell.kind = 'Aisle'

    // 孤立第 1 层库位 (2,2) 使其不可达
    const iso = draft.cells.find((c) => c.layer === 1 && c.row === 2 && c.column === 2)!
    iso.connectivity = GRID_DIR.None
    for (const c of draft.cells.filter((x) => x.layer === 1)) {
      if (c.row === 1 && c.column === 2) c.connectivity &= ~GRID_DIR.South
      if (c.row === 3 && c.column === 2) c.connectivity &= ~GRID_DIR.North
      if (c.row === 2 && c.column === 1) c.connectivity &= ~GRID_DIR.East
      if (c.row === 2 && c.column === 3) c.connectivity &= ~GRID_DIR.West
    }

    const issues = validateLayoutDraft(draft)
    expect(issues.some((i) => i.code === 'CHARGING_STATION_COUNT')).toBe(true)
    expect(issues.some((i) => i.code === 'LIFT_MISSING_HOIST_ACCESS')).toBe(true)
    expect(issues.some((i) => i.code === 'LOCATION_UNREACHABLE' && i.row === 2 && i.column === 2)).toBe(true)
  })

  it('检测到端口冲突、设备编号重复与穿梭车越界电量', () => {
    const draft = createStarterLayout()
    draft.devices[1].port = draft.devices[0].port
    draft.devices[0].initialBattery = 120

    const issues = validateLayoutDraft(draft)
    expect(issues.some((i) => i.code === 'DEVICE_PORT_DUPLICATE')).toBe(true)
    expect(issues.some((i) => i.code === 'DEVICE_BATTERY_INVALID')).toBe(true)
  })

  it('检测到孤立井道口、缓冲位容量非法与仓库尺寸非法', () => {
    const draft = createStarterLayout()
    const cell = draft.cells.find((c) => c.layer === 1 && c.row === 2 && c.column === 2)!
    cell.kind = 'HoistAccess'
    draft.buffers[0].capacity = 0

    const issues = validateLayoutDraft(draft)
    expect(issues.some((i) => i.code === 'HOIST_ACCESS_ORPHAN')).toBe(true)
    expect(issues.some((i) => i.code === 'BUFFER_CAPACITY_INVALID')).toBe(true)

    const invalidDimDraft = { ...draft, rows: 0 }
    expect(validateLayoutDraft(invalidDimDraft).some((i) => i.code === 'WAREHOUSE_DIMENSIONS_INVALID')).toBe(true)
  })
})
