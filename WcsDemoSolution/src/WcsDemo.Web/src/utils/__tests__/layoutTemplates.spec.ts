import { describe, it, expect } from 'vitest'
import { createStarterLayout, resizeLayoutDraft } from '@/utils/layoutTemplates'
import { validateLayoutDraft } from '@/utils/layoutValidator'

describe('layoutTemplates 模板与尺寸缩放', () => {
  it('生成的任意合法尺寸模板均能通过布局校验', () => {
    const d1 = createStarterLayout({ warehouseName: '测试仓', rows: 4, columns: 6, layers: 3 })
    expect(d1.cells).toHaveLength(4 * 6 * 3)
    expect(validateLayoutDraft(d1)).toEqual([])
  })

  it('扩缩尺寸后裁剪越界联通并补齐新层充电桩与井道口', () => {
    const base = createStarterLayout({ rows: 3, columns: 4, layers: 2 })
    const expanded = resizeLayoutDraft(base, 4, 5, 3)
    expect(expanded.cells).toHaveLength(4 * 5 * 3)
    expect(validateLayoutDraft(expanded)).toEqual([])

    const shrunk = resizeLayoutDraft(expanded, 2, 3, 1)
    expect(shrunk.cells).toHaveLength(2 * 3 * 1)
    expect(shrunk.devices.every((d) => d.row <= 2 && d.column <= 3 && d.layer <= 1)).toBe(true)
    expect(validateLayoutDraft(shrunk)).toEqual([])
  })

  it('默认模板将 CONVEYOR-01 放在第 1 层独立边界格 (rows, 1) 且与 LIFT-01 不重叠，充电桩编码带坐标', () => {
    const d = createStarterLayout({ rows: 3, columns: 4, layers: 2 })
    const conv = d.devices.find((x) => x.deviceId === 'CONVEYOR-01')!
    const lift1 = d.devices.find((x) => x.deviceId === 'LIFT-01')!

    expect(conv.layer).toBe(1)
    expect(conv.row).toBe(3)
    expect(conv.column).toBe(1)
    expect(conv.row !== lift1.row || conv.column !== lift1.column).toBe(true)

    const convCell = d.cells.find((c) => c.layer === 1 && c.row === 3 && c.column === 1)!
    expect(convCell.kind).toBe('Conveyor')
    expect(d.chargingStations.every((s) => s.code === `CHG-L${s.layer}-R${s.row}-C${s.column}`)).toBe(true)
    expect(validateLayoutDraft(d)).toEqual([])
  })

  it('resizeLayoutDraft 保留同层多个充电桩不降级，并将落入内部的输送线自动钳位到第 1 层边界', () => {
    const base = createStarterLayout({ rows: 3, columns: 4, layers: 2 })
    // 第 1 层额外增加一个充电桩
    const extraChg = base.cells.find((c) => c.layer === 1 && c.row === 1 && c.column === 2)!
    extraChg.kind = 'ChargingStation'
    base.chargingStations.push({ code: 'CHG-L1-R1-C2', layer: 1, row: 1, column: 2 })

    // 第 1 层右下角 (3, 4) 增加第二条输送线，扩尺至 5×6 后 (3, 4) 将落入内部
    const conv2Cell = base.cells.find((c) => c.layer === 1 && c.row === 3 && c.column === 4)!
    conv2Cell.kind = 'Conveyor'
    base.devices.push({
      deviceId: 'CONVEYOR-02',
      kind: 'Conveyor',
      port: 5202,
      layer: 1,
      row: 3,
      column: 4,
      initialBattery: null,
    })

    const expanded = resizeLayoutDraft(base, 5, 6, 3)

    // 第 1 层保留 2 个充电桩，新增第 3 层充电桩采用坐标编码
    const l1Stations = expanded.chargingStations.filter((s) => s.layer === 1)
    expect(l1Stations).toHaveLength(2)
    const l3Stations = expanded.chargingStations.filter((s) => s.layer === 3)
    expect(l3Stations).toHaveLength(1)
    expect(l3Stations[0].code).toBe(`CHG-L3-R${l3Stations[0].row}-C${l3Stations[0].column}`)

    // CONVEYOR-02 钳位到第 1 层边界且对应格为 Conveyor，原内部格 (1, 3, 4) 复原为 Aisle
    const movedConv2 = expanded.devices.find((d) => d.deviceId === 'CONVEYOR-02')!
    expect(movedConv2.layer).toBe(1)
    expect(
      movedConv2.row === 1 ||
        movedConv2.row === 5 ||
        movedConv2.column === 1 ||
        movedConv2.column === 6,
    ).toBe(true)
    const movedCell = expanded.cells.find(
      (c) => c.layer === 1 && c.row === movedConv2.row && c.column === movedConv2.column,
    )!
    expect(movedCell.kind).toBe('Conveyor')
    const oldInnerCell = expanded.cells.find((c) => c.layer === 1 && c.row === 3 && c.column === 4)!
    expect(oldInnerCell.kind).toBe('Aisle')

    expect(validateLayoutDraft(expanded)).toEqual([])
  })
})
