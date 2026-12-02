import { describe, it, expect } from 'vitest'
import {
  LAYOUT_EXPORT_FORMAT,
  LAYOUT_EXPORT_SCHEMA_VERSION,
  buildLayoutExportPayload,
  formatLayoutExportFileName,
  parseImportedLayoutJson,
} from '@/utils/layoutPortability'
import { createStarterLayout } from '@/utils/layoutTemplates'
import { validateLayoutDraft } from '@/utils/layoutValidator'
import { toLayoutDraftDto } from '@/api/layouts'
import { GRID_DIR } from '@/utils/connectivityCodec'

describe('layoutPortability 布局导入导出编解码与严格校验', () => {
  it('支持 LayoutExportFileV1 往返导出与导入，100% 无损保留全部字段', () => {
    const draft = createStarterLayout({ rows: 3, columns: 4, layers: 2, warehouseName: '华东一号立体库' })
    // 修改充电桩自定义编码与缓冲位容量，验证无损往返
    draft.chargingStations[0].code = 'CHG-CUSTOM-A1'
    draft.buffers[0].code = 'BUF-CUSTOM-B1'
    draft.buffers[0].capacity = 3
    draft.devices[0].initialBattery = 72

    const payload = buildLayoutExportPayload(draft, 5)
    expect(payload.format).toBe(LAYOUT_EXPORT_FORMAT)
    expect(payload.schemaVersion).toBe(LAYOUT_EXPORT_SCHEMA_VERSION)
    expect(payload.sourceVersion).toBe(5)
    expect(typeof payload.exportedAt).toBe('string')

    const parsed = parseImportedLayoutJson(JSON.stringify(payload, null, 2))
    expect(parsed.ok).toBe(true)
    if (!parsed.ok) return

    expect(parsed.sourceFormat).toBe('envelope-v1')
    expect(parsed.draft).toEqual(draft)
    expect(validateLayoutDraft(parsed.draft)).toEqual([])
  })

  it('兼容直接导入 LayoutDraftDto / PublishedLayoutDto 并忽略服务端元数据字段', () => {
    const draft = createStarterLayout({ rows: 3, columns: 4, layers: 2, warehouseName: '发布版仓库' })
    const publishedDto = {
      warehouseId: 99,
      currentVersionNumber: 7,
      publishedAt: '2026-12-01T08:00:00Z',
      ...toLayoutDraftDto(draft),
    }

    const parsed = parseImportedLayoutJson(JSON.stringify(publishedDto))
    expect(parsed.ok).toBe(true)
    if (!parsed.ok) return

    expect(parsed.sourceFormat).toBe('draft')
    expect(parsed.draft).toEqual(draft)
    expect(validateLayoutDraft(parsed.draft)).toEqual([])
  })

  it('兼容直接导入 ApiResponse<PublishedLayoutDto> 响应包装体', () => {
    const draft = createStarterLayout({ rows: 3, columns: 4, layers: 2, warehouseName: '接口导出仓库' })
    const apiResponse = {
      success: true,
      message: 'ok',
      data: {
        warehouseId: 1,
        currentVersionNumber: 2,
        publishedAt: '2026-12-01T12:00:00Z',
        ...toLayoutDraftDto(draft),
      },
    }

    const parsed = parseImportedLayoutJson(JSON.stringify(apiResponse))
    expect(parsed.ok).toBe(true)
    if (!parsed.ok) return

    expect(parsed.sourceFormat).toBe('api-response')
    expect(parsed.draft).toEqual(draft)
  })

  it('兼容导入设备模拟器 layout.json（稀疏网格展开、deviceType 映射、自动补全充电桩与缓冲位）', () => {
    const simulatorJson = {
      version: 1,
      warehouse: { rows: 2, columns: 3, layers: 2 },
      grid: {
        defaultType: 'Location',
        defaultConnectivity: ['East', 'West'],
        cells: [
          { layer: 1, row: 1, column: 1, type: 'HoistAccess', connectivity: ['East', 'South'] },
          { layer: 1, row: 1, column: 2, type: 'ChargingStation', connectivity: ['East', 'West'] },
          { layer: 1, row: 1, column: 3, type: 'Buffer', connectivity: ['West', 'South'] },
          { layer: 1, row: 2, column: 1, type: 'Conveyor', connectivity: ['North', 'East'] },
          { layer: 2, row: 1, column: 1, type: 'HoistAccess', connectivity: ['East', 'South'] },
          { layer: 2, row: 1, column: 2, type: 'ChargingStation', connectivity: ['East', 'West'] },
          { layer: 2, row: 2, column: 1, type: 'Aisle', connectivity: ['North', 'East'] },
        ],
      },
      devices: [
        { deviceId: 'SHUTTLE-01', deviceType: 'Shuttle', port: 5101, row: 2, column: 2, layer: 1, initialBattery: 80 },
        { deviceId: 'CONVEYOR-01', deviceType: 'Conveyor', port: 5201, row: 2, column: 1, layer: 1 },
        { deviceId: 'LIFT-01', deviceType: 'Lift', port: 5301, row: 1, column: 1, layer: 1 },
      ],
      chargingStations: [],
    }

    const parsed = parseImportedLayoutJson(JSON.stringify(simulatorJson), '模拟器默认仓')
    expect(parsed.ok).toBe(true)
    if (!parsed.ok) return

    expect(parsed.sourceFormat).toBe('simulator')
    expect(parsed.draft.warehouseName).toBe('模拟器默认仓')
    expect(parsed.draft.cells).toHaveLength(2 * 3 * 2)

    // 稀疏展开的边界格 (2, 2, 3) 应由 defaultConnectivity ["East", "West"] 按边界钳制为 West
    const defaultBoundaryCell = parsed.draft.cells.find(
      (c) => c.layer === 2 && c.row === 2 && c.column === 3,
    )
    expect(defaultBoundaryCell?.kind).toBe('Location')
    expect(defaultBoundaryCell?.connectivity).toBe(GRID_DIR.West)

    // deviceType 映射为 kind，省略 initialBattery 归一为 null
    expect(parsed.draft.devices).toEqual([
      { deviceId: 'SHUTTLE-01', kind: 'Shuttle', port: 5101, row: 2, column: 2, layer: 1, initialBattery: 80 },
      { deviceId: 'CONVEYOR-01', kind: 'Conveyor', port: 5201, row: 2, column: 1, layer: 1, initialBattery: null },
      { deviceId: 'LIFT-01', kind: 'Lift', port: 5301, row: 1, column: 1, layer: 1, initialBattery: null },
    ])

    // 自动补全充电桩与缓冲位元数据
    expect(parsed.draft.chargingStations).toEqual([
      { code: 'CHG-L1-R1-C2', layer: 1, row: 1, column: 2 },
      { code: 'CHG-L2-R1-C2', layer: 2, row: 1, column: 2 },
    ])
    expect(parsed.draft.buffers).toEqual([
      { code: 'BUF-L1-R1-C3', layer: 1, row: 1, column: 3, capacity: 1 },
    ])
  })

  it('省略 chargingStations 或 buffers 时按标准编码与容量 1 自动补全', () => {
    const draft = createStarterLayout({ rows: 3, columns: 4, layers: 1 })
    const dto = toLayoutDraftDto(draft)
    const stripped = {
      warehouseName: dto.warehouseName,
      rows: dto.rows,
      columns: dto.columns,
      layers: dto.layers,
      cells: dto.cells,
      devices: dto.devices,
    }

    const parsed = parseImportedLayoutJson(JSON.stringify(stripped))
    expect(parsed.ok).toBe(true)
    if (!parsed.ok) return

    expect(parsed.draft.chargingStations).toEqual([
      { code: 'CHG-L1-R1-C3', layer: 1, row: 1, column: 3 },
    ])
    expect(parsed.draft.buffers).toEqual([
      { code: 'BUF-L1-R3-C3', layer: 1, row: 3, column: 3, capacity: 1 },
    ])
  })

  it('严格拒绝非法结构：非法 JSON、非对象根节点、不支持的 schemaVersion、尺寸超限、非法枚举与联通方向、非整数坐标或端口', () => {
    // 非法 JSON
    expect(parseImportedLayoutJson('{broken').ok).toBe(false)
    // 非对象根节点
    expect(parseImportedLayoutJson('[]').ok).toBe(false)
    expect(parseImportedLayoutJson('"hello"').ok).toBe(false)

    const validDraft = toLayoutDraftDto(createStarterLayout({ rows: 2, columns: 2, layers: 1 }))

    // 不支持的 schemaVersion / format
    expect(
      parseImportedLayoutJson(
        JSON.stringify({ format: LAYOUT_EXPORT_FORMAT, schemaVersion: 2, layout: validDraft }),
      ).ok,
    ).toBe(false)
    expect(
      parseImportedLayoutJson(
        JSON.stringify({ format: 'other-format', schemaVersion: 1, layout: validDraft }),
      ).ok,
    ).toBe(false)

    // 尺寸非正整数或超上限
    expect(parseImportedLayoutJson(JSON.stringify({ ...validDraft, rows: 0 })).ok).toBe(false)
    expect(parseImportedLayoutJson(JSON.stringify({ ...validDraft, rows: 1.5 })).ok).toBe(false)
    expect(parseImportedLayoutJson(JSON.stringify({ ...validDraft, rows: 51 })).ok).toBe(false)
    expect(parseImportedLayoutJson(JSON.stringify({ ...validDraft, columns: 51 })).ok).toBe(false)
    expect(parseImportedLayoutJson(JSON.stringify({ ...validDraft, layers: 21 })).ok).toBe(false)
    expect(
      parseImportedLayoutJson(JSON.stringify({ ...validDraft, rows: 50, columns: 50, layers: 5 })).ok,
    ).toBe(false)

    // 非法 cell kind
    expect(
      parseImportedLayoutJson(
        JSON.stringify({
          ...validDraft,
          cells: [{ ...validDraft.cells[0], kind: 'UnknownKind' }],
        }),
      ).ok,
    ).toBe(false)

    // 非法 deviceType / device kind
    expect(
      parseImportedLayoutJson(
        JSON.stringify({
          ...validDraft,
          devices: [{ ...validDraft.devices[0], kind: 'Drone' }],
        }),
      ).ok,
    ).toBe(false)

    // 非法 connectivity token、原型链属性名与越界数值
    expect(
      parseImportedLayoutJson(
        JSON.stringify({
          ...validDraft,
          cells: [{ ...validDraft.cells[0], connectivity: 'NorthWest' }],
        }),
      ).ok,
    ).toBe(false)
    expect(
      parseImportedLayoutJson(
        JSON.stringify({
          ...validDraft,
          cells: [{ ...validDraft.cells[0], connectivity: 'constructor' }],
        }),
      ).ok,
    ).toBe(false)
    expect(
      parseImportedLayoutJson(
        JSON.stringify({
          ...validDraft,
          cells: [{ ...validDraft.cells[0], connectivity: '__proto__' }],
        }),
      ).ok,
    ).toBe(false)
    expect(
      parseImportedLayoutJson(
        JSON.stringify({
          ...validDraft,
          cells: [{ ...validDraft.cells[0], connectivity: ['constructor'] }],
        }),
      ).ok,
    ).toBe(false)
    expect(
      parseImportedLayoutJson(
        JSON.stringify({
          ...validDraft,
          cells: [{ ...validDraft.cells[0], connectivity: ['__proto__'] }],
        }),
      ).ok,
    ).toBe(false)
    expect(
      parseImportedLayoutJson(
        JSON.stringify({
          ...validDraft,
          cells: [{ ...validDraft.cells[0], connectivity: 99 }],
        }),
      ).ok,
    ).toBe(false)

    // 非整数坐标与端口
    expect(
      parseImportedLayoutJson(
        JSON.stringify({
          ...validDraft,
          cells: [{ ...validDraft.cells[0], row: 1.2 }],
        }),
      ).ok,
    ).toBe(false)
    expect(
      parseImportedLayoutJson(
        JSON.stringify({
          ...validDraft,
          devices: [{ ...validDraft.devices[0], port: 5101.5 }],
        }),
      ).ok,
    ).toBe(false)
  })

  it('formatLayoutExportFileName 清理 Windows 非法文件名字符并附加版本与时间戳', () => {
    const fixedDate = new Date(2026, 11, 2, 9, 5, 3) // 2026-12-02 09:05:03
    const fileName = formatLayoutExportFileName('主仓:A/B*?"<>|区', 3, fixedDate)
    expect(fileName).not.toMatch(/[\\/:*?"<>|]/)
    expect(fileName).toContain('v3')
    expect(fileName).toContain('20261202-090503')
    expect(fileName.endsWith('.json')).toBe(true)

    const draftFileName = formatLayoutExportFileName('   ', null, fixedDate)
    expect(draftFileName).not.toMatch(/[\\/:*?"<>|]/)
    expect(draftFileName).toContain('draft')
    expect(draftFileName.endsWith('.json')).toBe(true)
  })
})
