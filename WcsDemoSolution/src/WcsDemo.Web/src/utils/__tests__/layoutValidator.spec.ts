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

  it('允许同层配置多个充电桩（>= 2），仅当该层为 0 个时触发 CHARGING_STATION_COUNT', () => {
    const draft = createStarterLayout({ rows: 3, columns: 4, layers: 2 })
    const secondStationCell = draft.cells.find(
      (c) => c.layer === 1 && c.row === 1 && c.column === 2,
    )!
    secondStationCell.kind = 'ChargingStation'
    draft.chargingStations.push({
      code: 'CHG-L1-R1-C2',
      layer: 1,
      row: 1,
      column: 2,
    })

    expect(validateLayoutDraft(draft)).toEqual([])
  })

  it('校验输送线格与输送线设备的第 1 层、边界、唯一坐标、双向一对一与非孤立联通约束', () => {
    const draft = createStarterLayout({ rows: 4, columns: 4, layers: 2 })

    // 1. 输送线格位于第 2 层边界 -> CONVEYOR_LAYER_INVALID + CONVEYOR_CELL_ORPHAN
    const l2Cell = draft.cells.find((c) => c.layer === 2 && c.row === 4 && c.column === 1)!
    l2Cell.kind = 'Conveyor'

    // 2. 输送线格位于第 1 层内部 -> CONVEYOR_NOT_ON_BOUNDARY + CONVEYOR_CELL_ORPHAN
    const innerCell = draft.cells.find((c) => c.layer === 1 && c.row === 2 && c.column === 2)!
    innerCell.kind = 'Conveyor'

    // 3. 输送线设备位于第 2 层 -> CONVEYOR_LAYER_INVALID + CONVEYOR_MISSING_CELL
    draft.devices.push({
      deviceId: 'CONVEYOR-02',
      kind: 'Conveyor',
      port: 5202,
      layer: 2,
      row: 4,
      column: 2,
      initialBattery: null,
    })

    // 4. 输送线设备位于第 1 层内部 -> CONVEYOR_NOT_ON_BOUNDARY + CONVEYOR_MISSING_CELL
    draft.devices.push({
      deviceId: 'CONVEYOR-03',
      kind: 'Conveyor',
      port: 5203,
      layer: 1,
      row: 2,
      column: 3,
      initialBattery: null,
    })

    // 5. 与 CONVEYOR-01 坐标重复 -> CONVEYOR_COORD_DUPLICATE
    const conv1 = draft.devices.find((d) => d.deviceId === 'CONVEYOR-01')!
    draft.devices.push({
      deviceId: 'CONVEYOR-04',
      kind: 'Conveyor',
      port: 5204,
      layer: 1,
      row: conv1.row,
      column: conv1.column,
      initialBattery: null,
    })

    // 6. 孤立无联通方向的输送线格 -> SPECIAL_CELL_DISCONNECTED
    const disconnectedConv = draft.cells.find((c) => c.layer === 1 && c.row === 4 && c.column === 4)!
    disconnectedConv.kind = 'Conveyor'
    disconnectedConv.connectivity = GRID_DIR.None
    for (const c of draft.cells.filter((x) => x.layer === 1)) {
      if (c.row === 3 && c.column === 4) c.connectivity &= ~GRID_DIR.South
      if (c.row === 4 && c.column === 3) c.connectivity &= ~GRID_DIR.East
    }

    const issues = validateLayoutDraft(draft)
    expect(issues.some((i) => i.code === 'CONVEYOR_LAYER_INVALID' && i.layer === 2 && i.row === 4 && i.column === 1)).toBe(true)
    expect(issues.some((i) => i.code === 'CONVEYOR_LAYER_INVALID' && i.deviceId === 'CONVEYOR-02')).toBe(true)
    expect(issues.some((i) => i.code === 'CONVEYOR_NOT_ON_BOUNDARY' && i.layer === 1 && i.row === 2 && i.column === 2)).toBe(true)
    expect(issues.some((i) => i.code === 'CONVEYOR_NOT_ON_BOUNDARY' && i.deviceId === 'CONVEYOR-03')).toBe(true)
    expect(issues.some((i) => i.code === 'CONVEYOR_COORD_DUPLICATE' && i.deviceId === 'CONVEYOR-04')).toBe(true)
    expect(issues.some((i) => i.code === 'CONVEYOR_MISSING_CELL' && i.deviceId === 'CONVEYOR-03')).toBe(true)
    expect(issues.some((i) => i.code === 'CONVEYOR_CELL_ORPHAN' && i.row === 2 && i.column === 2)).toBe(true)
    expect(issues.some((i) => i.code === 'SPECIAL_CELL_DISCONNECTED' && i.layer === 1 && i.row === 4 && i.column === 4)).toBe(true)
  })

  it('单层无提升机布局可从第 1 层输送线出发到达全部库位，多层无提升机时第 2 层库位报不可达', () => {
    // 单层无提升机：移除全部提升机与井道口
    const singleLayer = createStarterLayout({ rows: 3, columns: 4, layers: 1 })
    singleLayer.devices = singleLayer.devices.filter((d) => d.kind !== 'Lift')
    for (const c of singleLayer.cells) {
      if (c.kind === 'HoistAccess') c.kind = 'Aisle'
    }
    expect(validateLayoutDraft(singleLayer)).toEqual([])

    // 双层无提升机：第 2 层库位无法从第 1 层输送线跨层到达
    const twoLayerNoLift = createStarterLayout({ rows: 3, columns: 4, layers: 2 })
    twoLayerNoLift.devices = twoLayerNoLift.devices.filter((d) => d.kind !== 'Lift')
    for (const c of twoLayerNoLift.cells) {
      if (c.kind === 'HoistAccess') c.kind = 'Aisle'
    }
    const issues = validateLayoutDraft(twoLayerNoLift)
    expect(issues.some((i) => i.code === 'LOCATION_UNREACHABLE' && i.layer === 2)).toBe(true)
    expect(issues.some((i) => i.code === 'LOCATION_UNREACHABLE' && i.layer === 1)).toBe(false)
  })

  it('当库位只能通过同层横穿 HoistAccess 到达时，报 LOCATION_UNREACHABLE', () => {
    const draft = {
      warehouseName: '禁同层借道井道仓',
      rows: 2,
      columns: 3,
      layers: 2,
      cells: [
        // Layer 1: Conveyor(1,1) - HoistAccess(1,2) - Location(1,3)，Row 2 在 (2,2)-(2,3) 断开
        { layer: 1, row: 1, column: 1, kind: 'Conveyor' as const, connectivity: GRID_DIR.East | GRID_DIR.South },
        { layer: 1, row: 1, column: 2, kind: 'HoistAccess' as const, connectivity: GRID_DIR.West | GRID_DIR.East },
        { layer: 1, row: 1, column: 3, kind: 'Location' as const, connectivity: GRID_DIR.West | GRID_DIR.South },
        { layer: 1, row: 2, column: 1, kind: 'ChargingStation' as const, connectivity: GRID_DIR.North | GRID_DIR.East },
        { layer: 1, row: 2, column: 2, kind: 'Aisle' as const, connectivity: GRID_DIR.West },
        { layer: 1, row: 2, column: 3, kind: 'Aisle' as const, connectivity: GRID_DIR.North },
        // Layer 2: 正常连通
        { layer: 2, row: 1, column: 1, kind: 'Aisle' as const, connectivity: GRID_DIR.East | GRID_DIR.South },
        { layer: 2, row: 1, column: 2, kind: 'HoistAccess' as const, connectivity: GRID_DIR.West | GRID_DIR.East },
        { layer: 2, row: 1, column: 3, kind: 'Location' as const, connectivity: GRID_DIR.West | GRID_DIR.South },
        { layer: 2, row: 2, column: 1, kind: 'ChargingStation' as const, connectivity: GRID_DIR.North | GRID_DIR.East },
        { layer: 2, row: 2, column: 2, kind: 'Aisle' as const, connectivity: GRID_DIR.West | GRID_DIR.East },
        { layer: 2, row: 2, column: 3, kind: 'Aisle' as const, connectivity: GRID_DIR.North | GRID_DIR.West },
      ],
      chargingStations: [
        { code: 'CHG-L1', layer: 1, row: 2, column: 1 },
        { code: 'CHG-L2', layer: 2, row: 2, column: 1 },
      ],
      buffers: [],
      devices: [
        { deviceId: 'SHUTTLE-01', kind: 'Shuttle' as const, port: 5101, layer: 1, row: 2, column: 1, initialBattery: 100 },
        { deviceId: 'CONVEYOR-01', kind: 'Conveyor' as const, port: 5201, layer: 1, row: 1, column: 1, initialBattery: null },
        { deviceId: 'LIFT-01', kind: 'Lift' as const, port: 5301, layer: 1, row: 1, column: 2, initialBattery: null },
      ],
    }

    const issues = validateLayoutDraft(draft)
    expect(
      issues.some((i) => i.code === 'LOCATION_UNREACHABLE' && i.layer === 1 && i.row === 1 && i.column === 3),
    ).toBe(true)
  })

  it('当 HoistAccess 格未联通任何非 HoistAccess 邻格时，报 HOIST_ACCESS_NO_NON_HOIST_NEIGHBOR', () => {
    const draft = {
      warehouseName: '无外侧邻格井道仓',
      rows: 2,
      columns: 3,
      layers: 1,
      cells: [
        { layer: 1, row: 1, column: 1, kind: 'HoistAccess' as const, connectivity: GRID_DIR.East },
        { layer: 1, row: 1, column: 2, kind: 'HoistAccess' as const, connectivity: GRID_DIR.West | GRID_DIR.South },
        { layer: 1, row: 1, column: 3, kind: 'ChargingStation' as const, connectivity: GRID_DIR.South },
        { layer: 1, row: 2, column: 1, kind: 'Conveyor' as const, connectivity: GRID_DIR.East },
        { layer: 1, row: 2, column: 2, kind: 'Aisle' as const, connectivity: GRID_DIR.North | GRID_DIR.West | GRID_DIR.East },
        { layer: 1, row: 2, column: 3, kind: 'Location' as const, connectivity: GRID_DIR.North | GRID_DIR.West },
      ],
      chargingStations: [{ code: 'CHG-L1', layer: 1, row: 1, column: 3 }],
      buffers: [],
      devices: [
        { deviceId: 'SHUTTLE-01', kind: 'Shuttle' as const, port: 5101, layer: 1, row: 2, column: 2, initialBattery: 100 },
        { deviceId: 'CONVEYOR-01', kind: 'Conveyor' as const, port: 5201, layer: 1, row: 2, column: 1, initialBattery: null },
        { deviceId: 'LIFT-01', kind: 'Lift' as const, port: 5301, layer: 1, row: 1, column: 1, initialBattery: null },
        { deviceId: 'LIFT-02', kind: 'Lift' as const, port: 5302, layer: 1, row: 1, column: 2, initialBattery: null },
      ],
    }

    const issues = validateLayoutDraft(draft)
    expect(
      issues.some((i) => i.code === 'HOIST_ACCESS_NO_NON_HOIST_NEIGHBOR' && i.layer === 1 && i.row === 1 && i.column === 1),
    ).toBe(true)
  })
})
