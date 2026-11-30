import { describe, it, expect } from 'vitest'
import {
  GRID_DIR,
  parseGridDirection,
  formatGridDirection,
  oppositeDirection,
  clampConnectivityToBounds,
  defaultConnectivityForKind,
  formatLocationCode,
} from '@/utils/connectivityCodec'

describe('connectivityCodec 联通方向编解码', () => {
  it('能正确将位掩码格式化为后端可解析的逗号分隔 PascalCase 字符串', () => {
    expect(formatGridDirection(GRID_DIR.None)).toBe('None')
    expect(formatGridDirection(GRID_DIR.East | GRID_DIR.West)).toBe('East, West')
    expect(
      formatGridDirection(GRID_DIR.North | GRID_DIR.East | GRID_DIR.South | GRID_DIR.West),
    ).toBe('North, East, South, West')
  })

  it('能解析字符串、数组与数值掩码为标准四向位掩码', () => {
    expect(parseGridDirection('None')).toBe(0)
    expect(parseGridDirection('East, West')).toBe(GRID_DIR.East | GRID_DIR.West)
    expect(parseGridDirection('west,NORTH')).toBe(GRID_DIR.North | GRID_DIR.West)
    expect(parseGridDirection(['North', 'South'])).toBe(GRID_DIR.North | GRID_DIR.South)
    expect(parseGridDirection(15)).toBe(15)
  })

  it('oppositeDirection 返回正确的反方向', () => {
    expect(oppositeDirection(GRID_DIR.North)).toBe(GRID_DIR.South)
    expect(oppositeDirection(GRID_DIR.East)).toBe(GRID_DIR.West)
    expect(oppositeDirection(GRID_DIR.South)).toBe(GRID_DIR.North)
    expect(oppositeDirection(GRID_DIR.West)).toBe(GRID_DIR.East)
  })

  it('clampConnectivityToBounds 会裁剪指向网格外部的方向', () => {
    const all = GRID_DIR.North | GRID_DIR.East | GRID_DIR.South | GRID_DIR.West
    expect(clampConnectivityToBounds(all, 1, 1, 3, 4)).toBe(GRID_DIR.East | GRID_DIR.South)
    expect(clampConnectivityToBounds(all, 3, 4, 3, 4)).toBe(GRID_DIR.North | GRID_DIR.West)
    expect(clampConnectivityToBounds(all, 2, 2, 3, 4)).toBe(all)
  })

  it('defaultConnectivityForKind 对库位默认左右通、过道与特殊格默认四向通并裁边', () => {
    expect(defaultConnectivityForKind('Location', 2, 2, 3, 4)).toBe(GRID_DIR.East | GRID_DIR.West)
    expect(defaultConnectivityForKind('Location', 2, 1, 3, 4)).toBe(GRID_DIR.East)
    expect(defaultConnectivityForKind('Aisle', 1, 1, 3, 4)).toBe(GRID_DIR.East | GRID_DIR.South)
    expect(defaultConnectivityForKind('ChargingStation', 1, 3, 3, 4)).toBe(
      GRID_DIR.East | GRID_DIR.South | GRID_DIR.West,
    )
  })

  it('formatLocationCode 与后端 LocationCode.Format 完全一致', () => {
    expect(formatLocationCode(2, 5, 3)).toBe('R2-C05-L03')
    expect(formatLocationCode(10, 12, 1)).toBe('R10-C12-L01')
  })
})
