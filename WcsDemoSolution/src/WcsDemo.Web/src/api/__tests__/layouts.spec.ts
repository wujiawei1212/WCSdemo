import { describe, it, expect } from 'vitest'
import { toLayoutDraftDto, fromPublishedLayoutDto } from '@/api/layouts'
import { GRID_DIR } from '@/utils/connectivityCodec'
import type { LayoutDraftModel, PublishedLayoutDto } from '@/types/layout'

describe('layouts DTO 与内部模型互转', () => {
  it('将内部位掩码转为逗号分隔枚举字符串供后端反序列化', () => {
    const draft: LayoutDraftModel = {
      warehouseName: '主仓库',
      rows: 1,
      columns: 2,
      layers: 1,
      cells: [
        { layer: 1, row: 1, column: 1, kind: 'ChargingStation', connectivity: GRID_DIR.East },
        { layer: 1, row: 1, column: 2, kind: 'Location', connectivity: GRID_DIR.West },
      ],
      devices: [
        { deviceId: 'SHUTTLE-01', kind: 'Shuttle', port: 5101, row: 1, column: 1, layer: 1, initialBattery: 90 },
      ],
      chargingStations: [{ code: 'CHG-L1', layer: 1, row: 1, column: 1 }],
      buffers: [],
    }

    const dto = toLayoutDraftDto(draft)
    expect(dto.cells[0].connectivity).toBe('East')
    expect(dto.cells[1].connectivity).toBe('West')
  })

  it('将后端返回的 PublishedLayoutDto 解析为位掩码模型', () => {
    const dto: PublishedLayoutDto = {
      warehouseId: 1,
      warehouseName: '主仓库',
      rows: 1,
      columns: 2,
      layers: 1,
      currentVersionNumber: 3,
      publishedAt: '2026-11-30T10:00:00Z',
      cells: [
        { layer: 1, row: 1, column: 1, kind: 'Aisle', connectivity: 'East, South' },
        { layer: 1, row: 1, column: 2, kind: 'Location', connectivity: 'None' },
      ],
      devices: [],
      chargingStations: [],
      buffers: [],
    }

    const model = fromPublishedLayoutDto(dto)
    expect(model.currentVersionNumber).toBe(3)
    expect(model.cells[0].connectivity).toBe(GRID_DIR.East | GRID_DIR.South)
    expect(model.cells[1].connectivity).toBe(GRID_DIR.None)
  })

  it('fromPublishedLayoutDto 保留缓冲位 id，toLayoutDraftDto 剥离缓冲位 id', () => {
    const publishedDto: PublishedLayoutDto = {
      warehouseId: 1,
      warehouseName: '主仓库',
      rows: 1,
      columns: 2,
      layers: 1,
      currentVersionNumber: 1,
      publishedAt: '2026-12-14T10:00:00Z',
      cells: [
        { layer: 1, row: 1, column: 1, kind: 'Buffer', connectivity: 'East' },
        { layer: 1, row: 1, column: 2, kind: 'Buffer', connectivity: 'West' },
      ],
      devices: [],
      chargingStations: [],
      buffers: [
        { id: 101, code: 'BUF-1', layer: 1, row: 1, column: 1, capacity: 1 },
        { id: 102, code: 'BUF-2', layer: 1, row: 1, column: 2, capacity: 2 },
      ],
    }

    const model = fromPublishedLayoutDto(publishedDto)
    expect(model.buffers).toEqual([
      { id: 101, code: 'BUF-1', layer: 1, row: 1, column: 1, capacity: 1 },
      { id: 102, code: 'BUF-2', layer: 1, row: 1, column: 2, capacity: 2 },
    ])

    const draftDto = toLayoutDraftDto(model)
    expect(draftDto.buffers).toEqual([
      { code: 'BUF-1', layer: 1, row: 1, column: 1, capacity: 1 },
      { code: 'BUF-2', layer: 1, row: 1, column: 2, capacity: 2 },
    ])
    expect('id' in draftDto.buffers[0]).toBe(false)
    expect('id' in draftDto.buffers[1]).toBe(false)
  })
})
