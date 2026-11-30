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
})
